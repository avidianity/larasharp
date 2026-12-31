using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.Extensions.Primitives;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toon.Format;

namespace Larasharp.Framework.Http.Idempotency;

/// <summary>Runs an idempotent action once, captures its response, and replays stored responses.</summary>
internal static class IdempotentResponse
{
    internal const string ReplayedHeader = "Idempotent-Replayed";

    public static async Task RunAsync(
        HttpContext context,
        RequestDelegate next,
        IdempotencyStore store,
        IdempotencyOwner owner)
    {
        var original = context.Response.Body;
        var originalHeaders = context.Response.Headers.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.OrdinalIgnoreCase);
        var buffer = new BoundedBufferStream(original, store.MaxBodyBytes);
        await using var bufferLifetime = buffer.ConfigureAwait(false);
        context.Response.Body = buffer;
        var frameworkError = false;
        var settled = false;
        try
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                if (buffer.Overflowed || context.Response.HasStarted)
                    throw;

                if (await TryReleaseOnErrorAsync(context, store, owner, error).ConfigureAwait(false))
                {
                    settled = true;
                    throw;
                }

                buffer.Reset();
                RestoreHeaders(context.Response.Headers, originalHeaders);
                frameworkError = true;
                await context.RequestServices.GetRequiredService<ErrorRenderer>().WriteAsync(context, error).ConfigureAwait(false);
            }
            finally
            {
                context.Response.Body = original;
            }

            var pending = await SettleResponseAsync(context, store, owner, buffer, frameworkError).ConfigureAwait(false);
            settled = true;
            if (pending.FlushBuffer)
                await buffer.FlushBufferedAsync(context.RequestAborted).ConfigureAwait(false);
            else if (!pending.Body.IsEmpty)
                await original.WriteAsync(pending.Body, context.RequestAborted).ConfigureAwait(false);
        }
        finally
        {
            if (!settled)
                await AbandonSafelyAsync(store, owner).ConfigureAwait(false);
        }
    }

    private static async Task<bool> TryReleaseOnErrorAsync(
        HttpContext context,
        IdempotencyStore store,
        IdempotencyOwner owner,
        Exception error)
    {
        var messages = context.RequestServices.GetRequiredService<MessageCatalog>();
        var handler = context.RequestServices.GetService<IApplicationExceptionHandler>();
        if (!ShouldRelease(ErrorTranslation.Translate(error, messages, handler).Status))
            return false;

        await store.ReleaseAsync(owner).ConfigureAwait(false);
        return true;
    }

    private static async Task<(bool FlushBuffer, ReadOnlyMemory<byte> Body)> SettleResponseAsync(
        HttpContext context,
        IdempotencyStore store,
        IdempotencyOwner owner,
        BoundedBufferStream buffer,
        bool frameworkError)
    {
        if (ShouldRelease(context.Response.StatusCode))
        {
            await store.ReleaseAsync(owner).ConfigureAwait(false);
            return (true, default);
        }

        if (buffer.Overflowed)
        {
            await store.AbandonAsync(owner).ConfigureAwait(false);
            return (false, default);
        }

        var response = new StoredResponse(
            context.Response.StatusCode,
            context.Response.ContentType,
            context.Response.Headers.Location.ToString() is { Length: > 0 } location ? location : null,
            buffer.ToArray(), frameworkError,
            context.Response.Headers.RetryAfter.ToString() is { Length: > 0 } retry ? retry : null);
        await store.CompleteAsync(owner, response).ConfigureAwait(false);
        return (false, response.Body);
    }

    public static Task WriteAsync(HttpContext context, StoredResponse response, bool replayed)
    {
        context.Response.StatusCode = response.Status;
        context.Response.ContentType = response.ContentType;
        if (response.Location is not null)
            context.Response.Headers.Location = response.Location;
        if (response.RetryAfter is not null)
            context.Response.Headers.RetryAfter = response.RetryAfter;

        if (!replayed)
            return WriteRawAsync(context, response.Body);

        context.Response.Headers[ReplayedHeader] = "true";
        return WriteReplayedAsync(context, response);
    }

    private static Task WriteReplayedAsync(HttpContext context, StoredResponse response)
    {
        if (response.Body.IsEmpty)
            return Task.CompletedTask;

        var requested = MediaTypes.Negotiate(context.Request);
        var storedToon = MediaTypes.IsToon(response.ContentType);
        var storedJson = MediaTypes.IsJson(response.ContentType);
        if (!storedToon && !storedJson)
            return WriteRawAsync(context, response.Body);

        MediaTypes.AppendVaryAccept(context.Response.Headers);
        if (TryBuildNegotiatedReplay(response, requested, storedToon, context.TraceIdentifier, out var contentType, out var payload))
        {
            context.Response.ContentType = contentType;
            context.Response.ContentLength = payload.Length;
            return context.Response.Body.WriteAsync(payload, context.RequestAborted).AsTask();
        }

        return WriteRawAsync(context, response.Body);
    }

    private static bool TryBuildNegotiatedReplay(
        StoredResponse response,
        ResponseFormat requested,
        bool storedToon,
        string requestId,
        out string contentType,
        out byte[] payload)
    {
        contentType = response.ContentType ?? MediaTypes.JsonUtf8;
        payload = [];
        var needsTranscode = (requested == ResponseFormat.Toon) != storedToon;
        if (!needsTranscode && !response.FrameworkError)
            return false;

        if (!TryParsePayloadNode(response.Body, storedToon, out var node))
            return false;

        if (response.FrameworkError && node is JsonObject errorObject)
            errorObject["request_id"] = requestId;

        if (requested == ResponseFormat.Toon)
        {
            contentType = MediaTypes.ToonUtf8;
            payload = ToonEncoder.EncodeToBytes(node);
            return true;
        }

        contentType = MediaTypes.JsonUtf8;
        payload = JsonSerializer.SerializeToUtf8Bytes(node);
        return true;
    }

    private static bool TryParsePayloadNode(ReadOnlyMemory<byte> body, bool isToon, out JsonNode? node)
    {
        try
        {
            node = isToon
                ? ToonCodec.DecodeNode(Encoding.UTF8.GetString(body.Span))
                : JsonNode.Parse(body.Span);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ToonFormatException)
        {
            node = null;
            return false;
        }
    }

    private static Task WriteRawAsync(HttpContext context, ReadOnlyMemory<byte> body) =>
        body.IsEmpty
            ? Task.CompletedTask
            : context.Response.Body.WriteAsync(body, context.RequestAborted).AsTask();

    private static async Task AbandonSafelyAsync(IdempotencyStore store, IdempotencyOwner owner)
    {
        try
        {
            await store.AbandonAsync(owner).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Keep the original request failure if abandonment cleanup cannot reach a backing store.
        }
    }

    private static bool ShouldRelease(int status) =>
        status is StatusCodes.Status401Unauthorized
            or StatusCodes.Status403Forbidden
            or StatusCodes.Status415UnsupportedMediaType
            or StatusCodes.Status422UnprocessableEntity;

    private static void RestoreHeaders(IHeaderDictionary headers, Dictionary<string, StringValues> snapshot)
    {
        foreach (var key in headers.Keys.ToList())
        {
            if (!snapshot.TryGetValue(key, out var original))
                headers.Remove(key);
            else if (headers[key] != original)
                headers[key] = original;
        }

        foreach (var (key, value) in snapshot)
        {
            if (!headers.ContainsKey(key))
                headers[key] = value;
        }
    }
}

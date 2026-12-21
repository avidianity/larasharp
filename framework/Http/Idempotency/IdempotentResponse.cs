using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.Extensions.Primitives;
using System.Text.Json;
using System.Text.Json.Nodes;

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
        using var buffer = new MemoryStream();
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
                var messages = context.RequestServices.GetRequiredService<MessageCatalog>();
                if (ShouldReleaseOnError(ErrorTranslation.Translate(error, messages).Status))
                {
                    await store.ReleaseAsync(owner).ConfigureAwait(false);
                    settled = true;
                    throw;
                }
                buffer.SetLength(0);
                RestoreHeaders(context.Response.Headers, originalHeaders);
                frameworkError = true;
                await context.RequestServices.GetRequiredService<ErrorRenderer>().WriteAsync(context, error).ConfigureAwait(false);
            }
            finally
            {
                context.Response.Body = original;
            }

            if (ShouldReleaseOnStatus(context.Response.StatusCode))
            {
                await store.ReleaseAsync(owner).ConfigureAwait(false);
                settled = true;
                if (buffer.Length > 0)
                {
                    await original.WriteAsync(buffer.ToArray(), context.RequestAborted).ConfigureAwait(false);
                }

                return;
            }

            var response = new StoredResponse(
                context.Response.StatusCode,
                context.Response.ContentType,
                context.Response.Headers.Location.ToString() is { Length: > 0 } location ? location : null,
                buffer.ToArray(), frameworkError,
                context.Response.Headers.RetryAfter.ToString() is { Length: > 0 } retry ? retry : null);
            await store.CompleteAsync(owner, response).ConfigureAwait(false);
            settled = true;
            if (!response.Body.IsEmpty)
            {
                await original.WriteAsync(response.Body, context.RequestAborted).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!settled)
                await AbandonSafelyAsync(store, owner).ConfigureAwait(false);
        }
    }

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

    public static Task WriteAsync(HttpContext context, StoredResponse response, bool replayed)
    {
        context.Response.StatusCode = response.Status;
        context.Response.ContentType = response.ContentType;
        if (response.Location is not null)
        {
            context.Response.Headers.Location = response.Location;
        }

        if (response.RetryAfter is not null)
            context.Response.Headers.RetryAfter = response.RetryAfter;

        if (replayed)
        {
            context.Response.Headers[ReplayedHeader] = "true";
            if (response.FrameworkError)
            {
                if (MediaTypes.IsToon(response.ContentType))
                {
                    var rewritten = ToonCodec.RewriteRequestId(response.Body, context.TraceIdentifier);
                    return context.Response.Body.WriteAsync(rewritten, context.RequestAborted).AsTask();
                }

                var error = JsonNode.Parse(response.Body.Span)!.AsObject();
                error["request_id"] = context.TraceIdentifier;
                return JsonSerializer.SerializeAsync(context.Response.Body, error, cancellationToken: context.RequestAborted);
            }
        }

        return response.Body.IsEmpty
            ? Task.CompletedTask
            : context.Response.Body.WriteAsync(response.Body, context.RequestAborted).AsTask();
    }

    private static bool ShouldReleaseOnError(int status) =>
        status is StatusCodes.Status401Unauthorized
            or StatusCodes.Status403Forbidden
            or StatusCodes.Status422UnprocessableEntity;

    private static bool ShouldReleaseOnStatus(int status) =>
        status is StatusCodes.Status401Unauthorized
            or StatusCodes.Status403Forbidden
            or StatusCodes.Status415UnsupportedMediaType;

    private static void RestoreHeaders(IHeaderDictionary headers, Dictionary<string, StringValues> snapshot)
    {
        foreach (var key in headers.Keys.ToList())
        {
            if (!snapshot.TryGetValue(key, out var original))
            {
                headers.Remove(key);
            }
            else if (headers[key] != original)
            {
                headers[key] = original;
            }
        }

        foreach (var (key, value) in snapshot)
        {
            if (!headers.ContainsKey(key))
            {
                headers[key] = value;
            }
        }
    }
}

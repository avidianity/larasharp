using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.AspNetCore.Http.Features;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>
/// Replays the first response for a repeated <c>Idempotency-Key</c> instead of running the action again.
/// Keys are scoped to the caller and the operation, and a changed request with the same key is refused.
/// Every completed response is kept, including errors, so an uncertain outcome is never resubmitted blindly.
/// </summary>
public static class IdempotencyMiddleware
{
    public const string Header = "Idempotency-Key";
    public const string ReplayedHeader = IdempotentResponse.ReplayedHeader;
    public const string Field = "idempotency_key";
    public const int MaxKeyLength = 255;
    public const string KeyReusedCode = "idempotency_key_reused";
    public const string RequiredKey = "http-validation.IdempotencyKeyRequired";
    public const string TooLongKey = "http-validation.IdempotencyKeyTooLong";
    public const string InvalidKey = "http-validation.IdempotencyKeyInvalid";

    internal static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var policy = context.GetEndpoint()?.Metadata.GetMetadata<IdempotentAttribute>();
        if (policy is null || ReadKey(context, policy.Required) is not { } key)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var maxBytes = ResolveBodyLimit(context);
        context.Request.EnableBuffering(
            bufferThreshold: (int)Math.Clamp(maxBytes, 32 * 1024, 128 * 1024),
            bufferLimit: maxBytes);
        var store = context.RequestServices.GetRequiredService<IdempotencyStore>();
        var fingerprint = await FingerprintAsync(context, maxBytes).ConfigureAwait(false);
        context.Request.Body.Position = 0;
        var claim = await store.ClaimAsync(Scope(context, key), fingerprint, context.RequestAborted).ConfigureAwait(false);
        switch (claim)
        {
            case IdempotencyReplay replay:
                await IdempotentResponse.WriteAsync(context, replay.Response, replayed: true).ConfigureAwait(false);
                break;
            case IdempotencyOwner owner:
                await IdempotentResponse.RunAsync(context, next, store, owner).ConfigureAwait(false);
                break;
            default:
                throw HttpException.Conflict(KeyReusedCode);
        }
    }

    private static string? ReadKey(HttpContext context, bool required)
    {
        var messages = context.RequestServices.GetRequiredService<MessageCatalog>();
        var values = context.Request.Headers[Header];
        if (values.Count == 0)
        {
            return MissingKey(messages, required);
        }

        if (values.Count > 1)
        {
            throw Invalid(messages.Get(InvalidKey));
        }

        var raw = values[0] ?? string.Empty;
        if (raw.Length == 0)
        {
            return MissingKey(messages, required);
        }

        if (IsInvalidKey(raw))
        {
            throw Invalid(messages.Get(InvalidKey));
        }

        return raw.Length <= MaxKeyLength
            ? raw
            : throw Invalid(messages.Format(TooLongKey, ("MaxLength", MaxKeyLength)));
    }

    private static string? MissingKey(MessageCatalog messages, bool required) =>
        required ? throw Invalid(messages.Get(RequiredKey)) : null;

    private static bool IsInvalidKey(string raw) =>
        string.IsNullOrWhiteSpace(raw) || raw.Any(static ch => ch < 0x20 || ch == 0x7F);

    private static string Scope(HttpContext context, string key)
    {
        var caller = context.RequestServices.GetRequiredService<IOptions<HttpOptions>>().Value.Caller(context);
        var operation = context.Request.Method + " " + (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        if (HttpOptions.AuthenticatedUserId(context) is not null)
            return string.Join('\n', caller, operation, key);

        var parts = new List<string>(5) { caller };
        if (HttpOptions.HashHeader(context.Request.Headers.Authorization) is { } authHash)
            parts.Add("auth:" + authHash);
        var cookieHash = context.Features.Get<IRequestCookiesFeature>() is DecryptedRequestCookiesFeature decryptedCookies
            ? decryptedCookies.ComputeCanonicalHash()
            : HttpOptions.HashHeader(context.Request.Headers.Cookie);
        if (cookieHash is not null)
            parts.Add("cookie:" + cookieHash);
        parts.Add(operation);
        parts.Add(key);
        return string.Join('\n', parts);
    }

    private static long ResolveBodyLimit(HttpContext context)
    {
        var configured = context.RequestServices.GetRequiredService<IOptions<HttpOptions>>().Value.MaxRequestBodyBytes;
        var featureLimit = context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize;
        return featureLimit is > 0 ? featureLimit.Value : configured;
    }

    private static async Task<string> FingerprintAsync(HttpContext context, long maxBytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(
            context.Request.Path + context.Request.QueryString + "\n" + (context.Request.ContentType ?? "") + "\n"));
        if (context.Request.Body.CanSeek)
        {
            context.Request.Body.Position = 0;
            var buffer = new byte[8192];
            long totalRead = 0;
            try
            {
                int read;
                while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted).ConfigureAwait(false)) > 0)
                {
                    totalRead += read;
                    if (totalRead > maxBytes)
                        throw HttpException.FromStatus(StatusCodes.Status413PayloadTooLarge);
                    hash.AppendData(buffer, 0, read);
                }
            }
            catch (IOException error) when (totalRead >= maxBytes || error.Message.Contains("Buffer limit", StringComparison.OrdinalIgnoreCase))
            {
                throw HttpException.FromStatus(StatusCodes.Status413PayloadTooLarge, error);
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static HttpException Invalid(string message) =>
        HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { [Field] = [message] });
}

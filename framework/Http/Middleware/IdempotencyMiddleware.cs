using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Exceptions;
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

    /// <summary>Opts the routes in. A required key must be present on every request.</summary>
    public static TBuilder Idempotent<TBuilder>(this TBuilder builder, bool required = false)
        where TBuilder : IEndpointConventionBuilder
    {
        return builder.WithMetadata(new IdempotentAttribute(required));
    }

    internal static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var policy = context.GetEndpoint()?.Metadata.GetMetadata<IdempotentAttribute>();
        if (policy is null || ReadKey(context, policy.Required) is not { } key)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        context.Request.EnableBuffering();
        var store = context.RequestServices.GetRequiredService<IdempotencyStore>();
        var fingerprint = await FingerprintAsync(context).ConfigureAwait(false);
        context.Request.Body.Position = 0;
        var claim = await store.ClaimAsync(Scope(context, key), fingerprint, context.RequestAborted).ConfigureAwait(false);
        switch (claim)
        {
            case IdempotencyStore.Replay replay:
                await IdempotentResponse.WriteAsync(context, replay.Response, replayed: true).ConfigureAwait(false);
                break;
            case IdempotencyStore.Owner owner:
                await IdempotentResponse.RunAsync(context, next, store, owner).ConfigureAwait(false);
                break;
            default:
                throw HttpException.Conflict(KeyReusedCode);
        }
    }

    private static string? ReadKey(HttpContext context, bool required)
    {
        var messages = context.RequestServices.GetRequiredService<MessageCatalog>();
        var key = context.Request.Headers[Header].ToString();
        if (key.Length == 0)
        {
            return required ? throw Invalid(messages.Get(RequiredKey)) : null;
        }

        return key.Length <= MaxKeyLength ? key : throw Invalid(messages.Format(TooLongKey, ("MaxLength", MaxKeyLength)));
    }

    private static string Scope(HttpContext context, string key)
    {
        var caller = context.RequestServices.GetRequiredService<IOptions<HttpOptions>>().Value.Caller(context);
        var operation = context.Request.Method + " " + (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        return string.Join('\n', caller, operation, key);
    }

    private static async Task<string> FingerprintAsync(HttpContext context)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(context.Request.Path + context.Request.QueryString + "\n"));
        if (context.Request.Body.CanSeek)
        {
            context.Request.Body.Position = 0;
            var buffer = new byte[8192];
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static HttpException Invalid(string message) =>
        HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { [Field] = [message] });
}

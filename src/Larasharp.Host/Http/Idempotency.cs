using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Larasharp.Host.Http;

/// <summary>Marks a route that honors the <c>Idempotency-Key</c> header.</summary>
internal sealed record IdempotencyMetadata(bool Required);

/// <summary>
/// Replays the first response for a repeated <c>Idempotency-Key</c> instead of running the action again.
/// Keys are scoped to the caller and the operation, and a changed request with the same key is refused.
/// Every completed response is kept, including errors, so an uncertain outcome is never resubmitted blindly.
/// </summary>
internal static class Idempotency
{
    public const string Header = "Idempotency-Key";
    public const string ReplayedHeader = "Idempotent-Replayed";
    public const string Field = "idempotency_key";
    public const int MaxKeyLength = 255;
    public const string KeyReusedCode = "idempotency_key_reused";
    public const string RequiredKey = "http-validation.IdempotencyKeyRequired";
    public const string TooLongKey = "http-validation.IdempotencyKeyTooLong";

    /// <summary>Opts the routes in. A required key must be present on every request.</summary>
    public static TBuilder Idempotent<TBuilder>(this TBuilder builder, bool required = false)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new IdempotencyMetadata(required));
        return builder.AddEndpointFilter(static (invocation, next) => InvokeAsync(invocation, next));
    }

    /// <summary>Keeps the body of opted-in requests readable after binding, so it can be fingerprinted.</summary>
    public static Task BufferAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IdempotencyMetadata>() is not null)
        {
            context.Request.EnableBuffering();
        }

        return next(context);
    }

    private static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var key = ReadKey(context);
        if (key is null)
        {
            return await next(invocation).ConfigureAwait(false);
        }

        var store = context.RequestServices.GetRequiredService<IdempotencyStore>();
        var claim = await store.ClaimAsync(Scope(context, key), await FingerprintAsync(context).ConfigureAwait(false), context.RequestAborted)
            .ConfigureAwait(false);
        return claim switch
        {
            IdempotencyStore.Replay replay => new ReplayResult(replay.Response),
            IdempotencyStore.Owner owner => await IdempotentResponse.RunAsync(invocation, next, store, owner).ConfigureAwait(false),
            _ => throw HttpException.Conflict(KeyReusedCode),
        };
    }

    private static string? ReadKey(HttpContext context)
    {
        var messages = context.RequestServices.GetRequiredService<Messages>();
        var key = context.Request.Headers[Header].ToString();
        var required = context.GetEndpoint()?.Metadata.GetMetadata<IdempotencyMetadata>()?.Required ?? false;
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

    private sealed class ReplayResult(StoredResponse response) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => IdempotentResponse.WriteAsync(httpContext, response, replayed: true);
    }
}

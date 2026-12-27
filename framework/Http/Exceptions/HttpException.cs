using Larasharp.Framework.Foundation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>
/// The one exception type that becomes an HTTP error response.
/// Code throws it, and the error handler renders it; no endpoint builds an error response itself.
/// Use the factory methods, such as <see cref="NotFound"/>, for each status.
/// </summary>
public sealed class HttpException : Exception, IHttpException
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrors = new Dictionary<string, string[]>();

    public HttpException()
        : this(StatusCodes.Status500InternalServerError, ErrorCodes.ServerError)
    {
    }

    public HttpException(string message)
        : base(message)
    {
        Status = StatusCodes.Status500InternalServerError;
        Code = ErrorCodes.ServerError;
        MessageKey = ErrorCodes.MessageKey(Code);
    }

    public HttpException(string message, Exception innerException)
        : base(message, innerException)
    {
        Status = StatusCodes.Status500InternalServerError;
        Code = ErrorCodes.ServerError;
        MessageKey = ErrorCodes.MessageKey(Code);
    }

    private HttpException(int status, string code, string? messageKey = null, Exception? innerException = null)
        : base(code, innerException)
    {
        Status = status;
        Code = code;
        MessageKey = messageKey ?? ErrorCodes.MessageKey(code);
    }

    /// <summary>The HTTP status code.</summary>
    public int Status { get; }

    /// <inheritdoc />
    public int StatusCode => Status;

    /// <summary>A fixed word that clients can branch on.</summary>
    public string Code { get; }

    /// <summary>The <c>lang/en</c> key of the message shown to the user.</summary>
    public string MessageKey { get; }

    /// <summary>An optional explicit user-facing message that overrides <see cref="MessageKey"/>.</summary>
    public string? UserMessage { get; private init; }

    /// <summary>Field errors keyed by JSON path, such as <c>parts.0.sku</c>.</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; private init; } = NoErrors;

    /// <summary>Extra response headers, such as <c>Retry-After</c>.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; private init; } = new Dictionary<string, string>();

    public static HttpException BadRequest(string? message = null, string code = ErrorCodes.BadRequest) =>
        new(StatusCodes.Status400BadRequest, code) { UserMessage = NormalizeMessage(message) };

    /// <summary>A caller who is not signed in. Pass a challenge, such as <c>Bearer</c>, for the <c>WWW-Authenticate</c> header.</summary>
    public static HttpException Unauthenticated(string? message = null, string? challenge = null) =>
        new(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthenticated)
        {
            UserMessage = NormalizeMessage(message),
            Headers = challenge is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["WWW-Authenticate"] = challenge },
        };

    public static HttpException Forbidden(string? message = null) =>
        new(StatusCodes.Status403Forbidden, ErrorCodes.Forbidden) { UserMessage = NormalizeMessage(message) };

    public static HttpException NotFound(string? message = null) =>
        new(StatusCodes.Status404NotFound, ErrorCodes.NotFound) { UserMessage = NormalizeMessage(message) };

    /// <summary>A conflict with current state. Pass a specific code and message key when clients need to tell conflicts apart.</summary>
    public static HttpException Conflict(string code = ErrorCodes.Conflict, string? messageKey = null, string? message = null) =>
        new(StatusCodes.Status409Conflict, code, messageKey) { UserMessage = NormalizeMessage(message) };

    /// <summary>Failed validation with field errors keyed by JSON path.</summary>
    public static HttpException Validation(IReadOnlyDictionary<string, string[]> errors, string code = ErrorCodes.ValidationFailed) =>
        new(StatusCodes.Status422UnprocessableEntity, code) { Errors = errors };

    /// <summary>A refused request. Extra headers, such as the limiter's counts, are added to <c>Retry-After</c>.</summary>
    public static HttpException TooManyRequests(TimeSpan retryAfter, IEnumerable<KeyValuePair<string, string>>? headers = null)
    {
        var all = RetryAfter(retryAfter);
        foreach (var (name, value) in headers ?? [])
        {
            all[name] = value;
        }

        return new(StatusCodes.Status429TooManyRequests, ErrorCodes.TooManyRequests) { Headers = all };
    }

    /// <summary>An upstream service returned an unusable answer, so the outcome is unknown.</summary>
    public static HttpException BadGateway(Exception? innerException = null) =>
        new(StatusCodes.Status502BadGateway, ErrorCodes.BadGateway, innerException: innerException);

    /// <summary>A required service is down or paused. Pass a delay to tell clients when to retry.</summary>
    public static HttpException ServiceUnavailable(TimeSpan? retryAfter = null, Exception? innerException = null) =>
        new(StatusCodes.Status503ServiceUnavailable, ErrorCodes.ServiceUnavailable, innerException: innerException)
        {
            Headers = retryAfter is { } delay ? RetryAfter(delay) : new Dictionary<string, string>(),
        };

    internal static HttpException CacheUnavailable(Exception? error = null) =>
        new(StatusCodes.Status503ServiceUnavailable, ErrorCodes.ServiceUnavailable, innerException: error)
        {
            UserMessage = "The request cache is temporarily unavailable. Try again shortly.",
            Headers = RetryAfter(TimeSpan.FromSeconds(1)),
        };

    /// <summary>An upstream service did not respond in time.</summary>
    public static HttpException GatewayTimeout(Exception? innerException = null) =>
        new(StatusCodes.Status504GatewayTimeout, ErrorCodes.GatewayTimeout, innerException: innerException);

    /// <summary>An error for a status that has no factory, such as 413 from the server.</summary>
    public static HttpException FromStatus(int status, Exception? innerException = null) =>
        new(status, ErrorCodes.ForStatus(status), innerException: innerException);

    internal static HttpException FromHttpException(IHttpException source)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source.Headers is not null)
        {
            foreach (var (name, value) in source.Headers)
                headers[name] = value;
        }

        var cause = source as Exception;
        return new(source.StatusCode, ErrorCodes.ForStatus(source.StatusCode), innerException: cause)
        {
            UserMessage = source.StatusCode < StatusCodes.Status500InternalServerError ? NormalizeMessage(cause?.Message) : null,
            Headers = headers,
        };
    }

    internal static HttpException Authorization(int status, string? code, string? message)
    {
        var fallbackCode = ErrorCodes.ForStatus(status);
        var resolvedCode = string.IsNullOrWhiteSpace(code) ? fallbackCode : code;
        return new(status, resolvedCode, ErrorCodes.MessageKey(fallbackCode))
        {
            UserMessage = NormalizeMessage(message),
        };
    }

    internal static HttpException Maintenance(int status, int? retryAfterSeconds, string? message)
    {
        var headers = retryAfterSeconds is { } seconds
            ? RetryAfter(TimeSpan.FromSeconds(seconds))
            : new Dictionary<string, string>(StringComparer.Ordinal);
        headers["Cache-Control"] = "no-store";
        return new(status, ErrorCodes.ForStatus(status))
        {
            UserMessage = NormalizeMessage(message),
            Headers = headers,
        };
    }

    internal static int RetrySeconds(TimeSpan delay) => Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds));

    private static string? NormalizeMessage(string? message) =>
        string.IsNullOrWhiteSpace(message) ? null : message;

    private static Dictionary<string, string> RetryAfter(TimeSpan delay) => new(StringComparer.Ordinal)
    {
        ["Retry-After"] = RetrySeconds(delay).ToString(CultureInfo.InvariantCulture),
    };
}

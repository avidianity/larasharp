namespace Larasharp.Framework.Http.Exceptions;

/// <summary>The fixed error codes clients branch on, and the status each one belongs to.</summary>
internal static class ErrorCodes
{
    public const string BadRequest = "bad_request";
    public const string Unauthenticated = "unauthenticated";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";
    public const string MethodNotAllowed = "method_not_allowed";
    public const string Conflict = "conflict";
    public const string PayloadTooLarge = "payload_too_large";
    public const string UnsupportedMediaType = "unsupported_media_type";
    public const string ValidationFailed = "validation_failed";
    public const string TooManyRequests = "too_many_requests";
    public const string ServerError = "server_error";
    public const string BadGateway = "bad_gateway";
    public const string ServiceUnavailable = "service_unavailable";
    public const string GatewayTimeout = "gateway_timeout";

    private static readonly Dictionary<int, string> ByStatus = new()
    {
        [StatusCodes.Status400BadRequest] = BadRequest,
        [StatusCodes.Status401Unauthorized] = Unauthenticated,
        [StatusCodes.Status403Forbidden] = Forbidden,
        [StatusCodes.Status404NotFound] = NotFound,
        [StatusCodes.Status405MethodNotAllowed] = MethodNotAllowed,
        [StatusCodes.Status409Conflict] = Conflict,
        [StatusCodes.Status413PayloadTooLarge] = PayloadTooLarge,
        [StatusCodes.Status415UnsupportedMediaType] = UnsupportedMediaType,
        [StatusCodes.Status422UnprocessableEntity] = ValidationFailed,
        [StatusCodes.Status429TooManyRequests] = TooManyRequests,
        [StatusCodes.Status500InternalServerError] = ServerError,
        [StatusCodes.Status502BadGateway] = BadGateway,
        [StatusCodes.Status503ServiceUnavailable] = ServiceUnavailable,
        [StatusCodes.Status504GatewayTimeout] = GatewayTimeout,
    };

    /// <summary>Every code that has a status, for the startup message check.</summary>
    public static IEnumerable<string> All => ByStatus.Values;

    /// <summary>Returns the code for a status, falling back to the 4xx or 5xx code.</summary>
    public static string ForStatus(int status) =>
        ByStatus.TryGetValue(status, out var code) ? code : status < 500 ? BadRequest : ServerError;

    /// <summary>Returns the <c>lang/en</c> key of a code's message.</summary>
    public static string MessageKey(string code) => "http." + code;
}

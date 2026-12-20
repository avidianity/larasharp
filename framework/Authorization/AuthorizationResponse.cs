namespace Larasharp.Framework.Authorization;

/// <summary>Structured authorization decision carrying optional denial reason, code, and HTTP status.</summary>
public sealed record AuthorizationResponse
{
    private static readonly AuthorizationResponse AllowedDefault = new(true, null, null, null);
    private static readonly AuthorizationResponse DeniedDefault = new(false, null, null, null);

    private AuthorizationResponse(bool allowed, string? message, string? code, int? status)
    {
        Allowed = allowed;
        Message = message;
        Code = code;
        Status = status;
    }

    public bool Allowed { get; }
    public string? Message { get; }
    public string? Code { get; }
    public int? Status { get; }
    public bool Denied => !Allowed;

    public static AuthorizationResponse Allow(string? message = null, string? code = null) =>
        message is null && code is null ? AllowedDefault : new(true, message, code, null);

    public static AuthorizationResponse Deny(string? message = null, string? code = null, int? status = null)
    {
        if (status is < 400 or > 599)
            throw new ArgumentOutOfRangeException(nameof(status), "Denial status must be an HTTP 4xx or 5xx code.");
        return message is null && code is null && status is null ? DeniedDefault : new(false, message, code, status);
    }

    public static AuthorizationResponse DenyWithStatus(int status, string? message = null, string? code = null) =>
        Deny(message, code, status);

    public static AuthorizationResponse DenyAsNotFound(string? message = null, string? code = null) =>
        Deny(message, code, 404);

    public AuthorizationResponse Authorize()
    {
        if (Denied)
            throw new AuthorizationException(this);
        return this;
    }
}

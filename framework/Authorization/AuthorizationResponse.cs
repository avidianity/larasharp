namespace Larasharp.Framework.Authorization;

/// <summary>Structured authorization decision carrying optional denial reason, code, and HTTP status.</summary>
public sealed record AuthorizationResponse(bool Allowed, string? Message = null, string? Code = null, int? Status = null)
{
    private static readonly AuthorizationResponse AllowedDefault = new(true);
    private static readonly AuthorizationResponse DeniedDefault = new(false);

    public bool Denied => !Allowed;

    public static AuthorizationResponse Allow(string? message = null, string? code = null) =>
        message is null && code is null ? AllowedDefault : new(true, message, code);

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

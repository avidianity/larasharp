using System.Security.Claims;
using Larasharp.Framework.Authentication.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>Represents the outcome of authenticating an incoming request against a guard.</summary>
public sealed class AuthResult
{
    private AuthResult(
        bool isAuthenticated,
        string guard,
        ClaimsPrincipal? principal,
        IAuthenticatable? user,
        string? tokenId,
        string? failureReason)
    {
        IsAuthenticated = isAuthenticated;
        Guard = guard;
        Principal = principal;
        User = user;
        TokenId = tokenId;
        FailureReason = failureReason;
    }

    public bool IsAuthenticated { get; }

    public ClaimsPrincipal? Principal { get; }

    public IAuthenticatable? User { get; }

    public string? TokenId { get; }

    public string Guard { get; }

    public string? FailureReason { get; }

    public static AuthResult Succeeded(
        string guard,
        ClaimsPrincipal principal,
        IAuthenticatable? user = null,
        string? tokenId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(guard);
        ArgumentNullException.ThrowIfNull(principal);
        return new AuthResult(true, guard, principal, user, tokenId, null);
    }

    public static AuthResult Unauthenticated(string guard, string? failureReason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(guard);
        return new AuthResult(false, guard, null, null, null, failureReason);
    }

    public static AuthResult Failed(string guard, string failureReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(guard);
        ArgumentException.ThrowIfNullOrWhiteSpace(failureReason);
        return new AuthResult(false, guard, null, null, null, failureReason);
    }
}

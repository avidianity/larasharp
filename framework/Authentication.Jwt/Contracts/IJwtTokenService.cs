using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Authentication.Contracts;

/// <summary>Creates and validates RFC 7515 / RFC 7519 JSON Web Tokens.</summary>
public interface IJwtTokenService
{
    /// <summary>Creates and signs a compact JWS token carrying <paramref name="claims"/>.</summary>
    string CreateToken(
        IReadOnlyDictionary<string, object?> claims,
        TimeSpan? lifetime = null,
        string? tokenType = "access");

    /// <summary>Validates a compact JWS token and returns its decoded payload, throwing on failure.</summary>
    JwtToken Validate(string token, string? expectedTokenType = "access");

    /// <summary>Attempts to validate a compact JWS token without throwing on validation failure.</summary>
    bool TryValidate(
        string token,
        [NotNullWhen(true)] out JwtToken? parsed,
        out string? failureReason,
        string? expectedTokenType = "access");
}

namespace Larasharp.Framework.Authentication;

/// <summary>Checks the times, the issuer, the audience and the type of a token whose signature is valid.</summary>
internal sealed class JwtClaimChecks(JwtOptions options, TimeProvider time)
{
    internal bool TryValidate(
        Dictionary<string, object?> payload,
        string? expectedTokenType,
        out JwtValidatedClaims validated,
        out string? failureReason)
    {
        validated = default;
        if (!TryValidateTimestamps(payload, out var iat, out var nbf, out var exp, out failureReason)
            || !TryValidateStandardClaims(payload, expectedTokenType, out var issuer, out var audiences, out var tokenType, out failureReason))
        {
            return false;
        }

        validated = new JwtValidatedClaims(
            JwtJsonCodec.GetString(payload, "sub"),
            JwtJsonCodec.GetString(payload, "jti"),
            tokenType,
            issuer,
            audiences,
            iat,
            nbf,
            exp);
        return true;
    }

    private bool TryValidateTimestamps(
        Dictionary<string, object?> payload,
        out DateTimeOffset? iat,
        out DateTimeOffset? nbf,
        out DateTimeOffset? exp,
        out string? failureReason)
    {
        iat = null;
        nbf = null;
        exp = null;
        if (!JwtJsonCodec.TryGetNumericDate(payload, "exp", out exp)
            || !JwtJsonCodec.TryGetNumericDate(payload, "nbf", out nbf)
            || !JwtJsonCodec.TryGetNumericDate(payload, "iat", out iat))
        {
            failureReason = "malformed_timestamp";
            return false;
        }

        if (options.RequireExpiration && exp is null)
        {
            failureReason = "missing_expiration";
            return false;
        }

        var now = time.GetUtcNow();
        if (exp is not null && now - exp.Value >= options.Leeway)
        {
            failureReason = "token_expired";
            return false;
        }

        if (nbf is not null && nbf.Value - now > options.Leeway)
        {
            failureReason = "token_not_yet_valid";
            return false;
        }

        failureReason = null;
        return true;
    }

    private bool TryValidateStandardClaims(
        Dictionary<string, object?> payload,
        string? expectedTokenType,
        out string? issuer,
        out IReadOnlyList<string> audiences,
        out string? tokenType,
        out string? failureReason)
    {
        issuer = JwtJsonCodec.GetString(payload, "iss");
        audiences = JwtJsonCodec.GetAudiences(payload);
        tokenType = JwtJsonCodec.GetString(payload, "typ");

        if (!string.IsNullOrEmpty(options.Issuer)
            && !string.Equals(issuer, options.Issuer, StringComparison.Ordinal))
        {
            failureReason = "invalid_issuer";
            return false;
        }

        if (!string.IsNullOrEmpty(options.Audience)
            && !audiences.Contains(options.Audience, StringComparer.Ordinal))
        {
            failureReason = "invalid_audience";
            return false;
        }

        if (!string.IsNullOrEmpty(expectedTokenType)
            && !string.Equals(tokenType, expectedTokenType, StringComparison.Ordinal))
        {
            failureReason = "invalid_token_type";
            return false;
        }

        failureReason = null;
        return true;
    }
}

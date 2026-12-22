using System.Diagnostics.CodeAnalysis;
using System.Text;
using Larasharp.Framework.Authentication.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>RFC 7515 / RFC 7519 JWT creation and validation service backed by <see cref="TimeProvider"/>.</summary>
public sealed class JwtTokenService : IJwtTokenService
{
    private readonly JwtOptions options;
    private readonly TimeProvider time;

    public JwtTokenService(JwtOptions options, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
        this.time = time ?? TimeProvider.System;
    }

    public string CreateToken(
        IReadOnlyDictionary<string, object?> claims,
        TimeSpan? lifetime = null,
        string? tokenType = "access")
    {
        ArgumentNullException.ThrowIfNull(claims);
        var key = options.SigningKey
            ?? throw new InvalidOperationException("JWT signing key is not configured.");

        var ttl = lifetime ?? (string.Equals(tokenType, "refresh", StringComparison.Ordinal)
            ? options.RefreshTokenTtl
            : options.AccessTokenTtl);
        if (ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lifetime), "JWT token lifetime must be positive.");

        var now = time.GetUtcNow();
        var header = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["alg"] = options.Algorithm.ToHeaderName(),
            ["typ"] = "JWT",
        };
        if (key.KeyId is not null)
            header["kid"] = key.KeyId;

        var payload = BuildPayload(claims, now, ttl, tokenType);
        var encodedHeader = JwtCrypto.Base64UrlEncode(JwtJsonCodec.SerializeObject(header));
        var encodedPayload = JwtCrypto.Base64UrlEncode(JwtJsonCodec.SerializeObject(payload));
        var signingInput = $"{encodedHeader}.{encodedPayload}";
        var signature = JwtCrypto.Sign(options.Algorithm, key, Encoding.ASCII.GetBytes(signingInput));
        var encodedSignature = JwtCrypto.Base64UrlEncode(signature);

        JwtTelemetry.RecordCreated(options.Algorithm.ToHeaderName(), tokenType ?? "access");
        return $"{signingInput}.{encodedSignature}";
    }

    public JwtToken Validate(string token, string? expectedTokenType = "access")
    {
        if (TryValidate(token, out var parsed, out var reason, expectedTokenType))
            return parsed;

        throw new JwtValidationException(reason ?? "invalid_token", $"JWT validation failed: {reason ?? "invalid_token"}.");
    }

    public bool TryValidate(
        string token,
        [NotNullWhen(true)] out JwtToken? parsed,
        out string? failureReason,
        string? expectedTokenType = "access")
    {
        parsed = null;
        using var activity = JwtTelemetry.StartValidation(options.Algorithm.ToHeaderName());

        if (!TryDecodeParts(token, out var decoded, out failureReason)
            || !TryValidateHeader(decoded.HeaderBytes, out var header, out var keyId, out failureReason)
            || !TryVerifySignature(decoded.SigningInput, decoded.SignatureBytes, keyId, out failureReason))
        {
            return Reject(out failureReason, failureReason!);
        }

        if (!JwtJsonCodec.TryParseObject(decoded.PayloadBytes, out var payload))
            return Reject(out failureReason, "malformed_payload");

        if (!TryValidateClaims(payload, expectedTokenType, out var validated, out failureReason))
            return Reject(out failureReason, failureReason!);

        parsed = new JwtToken(
            header,
            payload,
            validated.Subject,
            validated.TokenId,
            validated.TokenType,
            validated.Issuer,
            validated.Audiences,
            validated.IssuedAt,
            validated.NotBefore,
            validated.ExpiresAt,
            keyId);

        JwtTelemetry.RecordValidated(options.Algorithm.ToHeaderName());
        return true;
    }

    private static bool TryDecodeParts(string token, out DecodedParts parts, out string? failureReason)
    {
        parts = default;
        failureReason = "malformed_token";
        if (string.IsNullOrWhiteSpace(token))
            return false;

        var segments = token.Split('.');
        if (segments.Length != 3
            || !JwtCrypto.TryBase64UrlDecode(segments[0], out var headerBytes)
            || !JwtCrypto.TryBase64UrlDecode(segments[1], out var payloadBytes)
            || !JwtCrypto.TryBase64UrlDecode(segments[2], out var signatureBytes))
        {
            return false;
        }

        parts = new DecodedParts(headerBytes, payloadBytes, signatureBytes, Encoding.ASCII.GetBytes($"{segments[0]}.{segments[1]}"));
        failureReason = null;
        return true;
    }

    private bool TryValidateHeader(
        byte[] headerBytes,
        out Dictionary<string, object?> header,
        out string? keyId,
        out string? failureReason)
    {
        keyId = null;
        if (!JwtJsonCodec.TryParseObject(headerBytes, out header))
        {
            failureReason = "malformed_header";
            return false;
        }

        if (header.ContainsKey("crit"))
        {
            failureReason = "unsupported_critical_header";
            return false;
        }

        var alg = JwtJsonCodec.GetString(header, "alg");
        if (string.IsNullOrEmpty(alg)
            || string.Equals(alg, "none", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(alg, options.Algorithm.ToHeaderName(), StringComparison.Ordinal))
        {
            failureReason = "invalid_algorithm";
            return false;
        }

        keyId = JwtJsonCodec.GetString(header, "kid");
        failureReason = null;
        return true;
    }

    private bool TryVerifySignature(byte[] signingInput, byte[] signature, string? keyId, out string? failureReason)
    {
        var keys = OrderedVerificationKeys(keyId);
        if (keys.Count == 0)
        {
            failureReason = "missing_signing_key";
            return false;
        }

        foreach (var key in keys)
        {
            if (JwtCrypto.Verify(options.Algorithm, key, signingInput, signature))
            {
                failureReason = null;
                return true;
            }
        }

        failureReason = "invalid_signature";
        return false;
    }

    private Dictionary<string, object?> BuildPayload(
        IReadOnlyDictionary<string, object?> claims,
        DateTimeOffset now,
        TimeSpan ttl,
        string? tokenType)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in claims)
            payload[key] = NormalizeClaimValue(value);

        if (!payload.TryGetValue("jti", out var existingJti) || existingJti is not string jti || string.IsNullOrWhiteSpace(jti))
            payload["jti"] = Guid.NewGuid().ToString("N");

        payload.TryAdd("iat", now.ToUnixTimeSeconds());
        payload.TryAdd("nbf", now.ToUnixTimeSeconds());
        payload["exp"] = now.Add(ttl).ToUnixTimeSeconds();

        if (!string.IsNullOrWhiteSpace(tokenType))
            payload["typ"] = tokenType;
        if (!string.IsNullOrWhiteSpace(options.Issuer) && !payload.ContainsKey("iss"))
            payload["iss"] = options.Issuer;
        if (!string.IsNullOrWhiteSpace(options.Audience) && !payload.ContainsKey("aud"))
            payload["aud"] = options.Audience;

        return payload;
    }

    private bool TryValidateClaims(
        Dictionary<string, object?> payload,
        string? expectedTokenType,
        out ValidatedClaims validated,
        out string? failureReason)
    {
        validated = default;
        if (!TryValidateTimestamps(payload, out var iat, out var nbf, out var exp, out failureReason)
            || !TryValidateStandardClaims(payload, expectedTokenType, out var issuer, out var audiences, out var tokenType, out failureReason))
        {
            return false;
        }

        validated = new ValidatedClaims(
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

    private List<JwtSigningKey> OrderedVerificationKeys(string? keyId)
    {
        var all = new List<JwtSigningKey>(1 + options.PreviousKeys.Count);
        if (options.SigningKey is not null)
            all.Add(options.SigningKey);
        all.AddRange(options.PreviousKeys);

        if (string.IsNullOrEmpty(keyId) || all.Count <= 1)
            return all;

        return [.. all.OrderByDescending(candidate => string.Equals(candidate.KeyId, keyId, StringComparison.Ordinal))];
    }

    private bool Reject(out string? failureReason, string reason)
    {
        failureReason = reason;
        JwtTelemetry.RecordRejected(options.Algorithm.ToHeaderName(), reason);
        return false;
    }

    private static object? NormalizeClaimValue(object? value) => value switch
    {
        DateTimeOffset dto => dto.ToUnixTimeSeconds(),
        DateTime dt => new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt).ToUnixTimeSeconds(),
        _ => value,
    };

    private readonly record struct DecodedParts(byte[] HeaderBytes, byte[] PayloadBytes, byte[] SignatureBytes, byte[] SigningInput);

    private readonly record struct ValidatedClaims(
        string? Subject,
        string? TokenId,
        string? TokenType,
        string? Issuer,
        IReadOnlyList<string> Audiences,
        DateTimeOffset? IssuedAt,
        DateTimeOffset? NotBefore,
        DateTimeOffset? ExpiresAt);
}

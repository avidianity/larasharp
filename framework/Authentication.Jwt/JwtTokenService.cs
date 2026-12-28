using Larasharp.Framework.Foundation.Isolation;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>RFC 7515 / RFC 7519 JWT creation and validation service backed by <see cref="TimeProvider"/>.</summary>
public sealed class JwtTokenService : IJwtTokenService
{
    private readonly JwtOptions options;
    private readonly TimeProvider time;
    private readonly JwtClaimChecks checks;
    private readonly IIsolationScope? isolation;

    public JwtTokenService(JwtOptions options, TimeProvider? time = null, IIsolationScope? isolation = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
        this.time = time ?? TimeProvider.System;
        this.isolation = isolation;
        checks = new JwtClaimChecks(options, this.time);
    }

    /// <summary>
    /// Gets the name of the place where the application that accepts the tokens keeps its revocations. Tokens carry it as a signed claim.
    /// Dependency injection sets it. Set it only on a service that you create to sign tokens for another application.
    /// </summary>
    public string? RevocationPlace { get; init; }

    private string? Scope => isolation is null ? IsolationFlow.Current : isolation.Current;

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
            ["typ"] = options.HeaderType,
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

        if (!TryReadSigned(token, out var header, out var keyId, out var payload, out failureReason))
            return Reject(out failureReason, failureReason!);

        if (!JwtBoundClaims.Match(payload, Scope, RevocationPlace))
            return Reject(out failureReason, "invalid_token");

        if (!checks.TryValidate(payload, expectedTokenType, out var validated, out failureReason))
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

    /// <summary>
    /// Returns the scope that issued a token of any type, or null.
    /// The token has passed every check except that its scope is the current one.
    /// </summary>
    internal string? FindScope(string token) =>
        TryReadSigned(token, out _, out _, out var payload, out _) && checks.TryValidate(payload, expectedTokenType: null, out _, out _)
            ? JwtBoundClaims.FindScope(payload, RevocationPlace)
            : null;

    /// <summary>
    /// Returns the scope that a token of any type names, without any check, so anybody can write it.
    /// Only a program in front of the application may use it, to choose the server that then verifies the token.
    /// </summary>
    internal static string? ReadUnverifiedScope(string token) =>
        TryDecodeParts(token, out var parts, out _) && JwtJsonCodec.TryParseObject(parts.PayloadBytes, out var payload)
            ? JwtBoundClaims.ReadScope(payload)
            : null;

    private bool TryReadSigned(
        string token,
        out Dictionary<string, object?> header,
        out string? keyId,
        out Dictionary<string, object?> payload,
        out string? failureReason)
    {
        header = payload = [];
        keyId = null;
        if (!TryDecodeParts(token, out var decoded, out failureReason)
            || !JwtHeader.TryValidate(options, decoded.HeaderBytes, out header, out keyId, out failureReason)
            || !TryVerifySignature(decoded.SigningInput, decoded.SignatureBytes, keyId, out failureReason))
        {
            return false;
        }

        failureReason = JwtJsonCodec.TryParseObject(decoded.PayloadBytes, out payload) ? null : "malformed_payload";
        return failureReason is null;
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
        JwtBoundClaims.Write(payload, Scope, RevocationPlace);

        return payload;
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
}

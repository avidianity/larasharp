namespace Larasharp.Framework.Authentication;

/// <summary>Configuration options for JWT creation, validation, key rotation, and extraction.</summary>
public sealed record JwtOptions
{
    public const string DefaultHeaderType = "JWT";

    public JwtAlgorithm Algorithm { get; init; } = JwtAlgorithm.HS256;

    public JwtSigningKey? SigningKey { get; init; }

    public IReadOnlyList<JwtSigningKey> PreviousKeys { get; init; } = [];

    public string? Issuer { get; init; }

    public string? Audience { get; init; }

    public TimeSpan AccessTokenTtl { get; init; } = TimeSpan.FromMinutes(60);

    public TimeSpan RefreshTokenTtl { get; init; } = TimeSpan.FromDays(14);

    public TimeSpan Leeway { get; init; } = TimeSpan.Zero;

    public bool RequireExpiration { get; init; } = true;

    /// <summary>Gets the <c>typ</c> header written to new tokens and required on validated tokens.</summary>
    /// <remarks>Tokens without a <c>typ</c> header are accepted only for the default <c>JWT</c> type.</remarks>
    public string HeaderType { get; init; } = DefaultHeaderType;

    public string? CookieName { get; init; }
}

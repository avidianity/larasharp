namespace Larasharp.Framework.Authentication;

/// <summary>Holds the registered claims of a valid token.</summary>
internal readonly record struct JwtValidatedClaims(
    string? Subject,
    string? TokenId,
    string? TokenType,
    string? Issuer,
    IReadOnlyList<string> Audiences,
    DateTimeOffset? IssuedAt,
    DateTimeOffset? NotBefore,
    DateTimeOffset? ExpiresAt);

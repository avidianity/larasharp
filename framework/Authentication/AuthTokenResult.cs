namespace Larasharp.Framework.Authentication;

/// <summary>Represents an issued access token and optional refresh token pair.</summary>
public sealed record AuthTokenResult(
    string AccessToken,
    string TokenType,
    DateTimeOffset ExpiresAt,
    string TokenId,
    string? RefreshToken = null,
    DateTimeOffset? RefreshExpiresAt = null);

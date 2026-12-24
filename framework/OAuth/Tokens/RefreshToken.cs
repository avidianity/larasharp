namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>A stored refresh token. The token itself is kept only as a hash.</summary>
internal sealed record RefreshToken(string GrantId, DateTimeOffset ExpiresAt, bool IsUsed);

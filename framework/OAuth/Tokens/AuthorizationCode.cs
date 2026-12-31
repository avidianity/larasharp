namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>A stored authorization code. The code itself is kept only as a hash.</summary>
internal sealed record AuthorizationCode(
    string GrantId, string RedirectUri, bool RedirectUriSupplied, string Challenge, DateTimeOffset ExpiresAt);

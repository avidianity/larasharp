namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>The successful result of a token request.</summary>
internal sealed record IssuedTokens(string AccessToken, string? RefreshToken, IReadOnlyList<string> Scopes);

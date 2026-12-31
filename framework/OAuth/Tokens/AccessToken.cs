namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>The verified claims of an access token. Its audience is not checked yet.</summary>
internal sealed record AccessToken(
    string Id,
    string GrantId,
    string ClientId,
    string Subject,
    IReadOnlyList<string> Audiences,
    IReadOnlyList<string> Scopes,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);

namespace Larasharp.Framework.OAuth;

/// <summary>Describes a client to create.</summary>
public sealed record NewOAuthClient(string Name)
{
    /// <summary>Gets whether the client can keep a secret. Browser, mobile, and command-line applications cannot.</summary>
    public bool IsConfidential { get; init; } = true;

    public IReadOnlyList<string> RedirectUris { get; init; } = [];

    public IReadOnlyList<string> GrantTypes { get; init; } = [OAuthGrantTypes.AuthorizationCode, OAuthGrantTypes.RefreshToken];

    /// <summary>Gets the scopes the client can request. Null allows every scope, but not for client credentials.</summary>
    public IReadOnlyList<string>? Scopes { get; init; }

    public bool IsFirstParty { get; init; }
}

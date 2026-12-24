namespace Larasharp.Framework.OAuth;

/// <summary>A registered client application. Its secret is never readable after creation.</summary>
public sealed record OAuthClient(string Id, string Name)
{
    /// <summary>Gets whether the client holds a secret and must authenticate with it.</summary>
    public bool IsConfidential => SecretHash is not null;

    public IReadOnlyList<string> RedirectUris { get; init; } = [];

    public IReadOnlyList<string> GrantTypes { get; init; } = [];

    /// <summary>Gets the scopes the client can request, or null when it can request every registered scope.</summary>
    public IReadOnlyList<string>? Scopes { get; init; }

    /// <summary>Gets whether the application owner runs this client, so its users are not asked for consent.</summary>
    public bool IsFirstParty { get; init; }

    /// <summary>Gets whether the client registered itself instead of being created by the application.</summary>
    public bool IsSelfRegistered { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? RevokedAt { get; init; }

    internal string? SecretHash { get; init; }

    internal bool Allows(string grantType) => GrantTypes.Contains(grantType, StringComparer.Ordinal);
}

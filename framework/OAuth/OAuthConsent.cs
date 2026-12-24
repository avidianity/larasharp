namespace Larasharp.Framework.OAuth;

/// <summary>The scopes a user has granted to a client for one resource.</summary>
public sealed record OAuthConsent(string ClientId, string Resource, IReadOnlyList<string> Scopes, DateTimeOffset GrantedAt);

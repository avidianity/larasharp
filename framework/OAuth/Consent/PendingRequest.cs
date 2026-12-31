namespace Larasharp.Framework.OAuth.Consent;

/// <summary>A validated authorization request that waits for the user to decide.</summary>
internal sealed record PendingRequest(
    string ClientId,
    string ClientName,
    string RedirectUri,
    bool RedirectUriSupplied,
    IReadOnlyList<string> Scopes,
    string? State,
    string Challenge,
    string Resource,
    bool IsRefreshable,
    DateTimeOffset ExpiresAt);

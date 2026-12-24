namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>One authorization given to a client. Every token of a family points at the same grant, so revoking it revokes them all.</summary>
internal sealed record Grant(
    string Id, string ClientId, string? UserId, IReadOnlyList<string> Scopes, string Resource, bool IsRefreshable);

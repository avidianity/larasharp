using Larasharp.Framework.Database;
using Larasharp.Framework.OAuth.Contracts;

namespace Larasharp.Framework.OAuth.Consent;

/// <summary>Remembers granted scopes per user, client, and resource.</summary>
internal sealed class ConsentStore(OAuthSql sql, TimeProvider time) : IOAuthConsents
{
    public async Task<IReadOnlyList<OAuthConsent>> ListAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var rows = await sql.ListAsync("list_consents", reader => (
            ClientId: reader.Get<string>("client_id"),
            Resource: reader.Get<string>("resource"),
            Scope: reader.Get<string>("scope"),
            GrantedAt: reader.Get<DateTimeOffset>("granted_at")), cancellationToken, ("user_id", userId)).ConfigureAwait(false);
        return [.. rows.GroupBy(row => (row.ClientId, row.Resource)).Select(group => new OAuthConsent(
            group.Key.ClientId, group.Key.Resource, [.. group.Select(row => row.Scope)], group.Max(row => row.GrantedAt)))];
    }

    public Task RevokeAsync(string userId, string clientId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        return ForgetAsync("delete_user_client_consents", "revoke_user_client_grants", cancellationToken, ("user_id", userId), ("client_id", clientId));
    }

    public Task RevokeAllAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return ForgetAsync("delete_user_consents", "revoke_user_grants", cancellationToken, ("user_id", userId));
    }

    internal async Task<bool> CoversAsync(string userId, PendingRequest request, CancellationToken cancellationToken)
    {
        var consents = await ListAsync(userId, cancellationToken).ConfigureAwait(false);
        return consents.Any(consent => consent.ClientId == request.ClientId && consent.Resource == request.Resource
            && request.Scopes.All(scope => consent.Scopes.Contains(scope, StringComparer.Ordinal)));
    }

    internal async Task RememberAsync(string userId, PendingRequest request, CancellationToken cancellationToken)
    {
        foreach (var scope in request.Scopes)
        {
            await sql.ExecuteAsync("insert_consent", cancellationToken,
                ("user_id", userId), ("client_id", request.ClientId), ("resource", request.Resource),
                ("scope", scope), ("granted_at", time.GetUtcNow())).ConfigureAwait(false);
        }
    }

    private Task<int> ForgetAsync(string delete, string revoke, CancellationToken cancellationToken, params (string, object?)[] parameters) =>
        sql.TransactionAsync(async () =>
        {
            await sql.ExecuteAsync(delete, cancellationToken, parameters).ConfigureAwait(false);
            return await sql.ExecuteAsync(revoke, cancellationToken, [.. parameters, ("now", time.GetUtcNow())]).ConfigureAwait(false);
        }, cancellationToken);
}

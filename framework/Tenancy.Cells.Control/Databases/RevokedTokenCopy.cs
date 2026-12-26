using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Data;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Brings the revoked tokens of the new database to the old one. Without them, a sign-out during the move would be forgotten.</summary>
internal static class RevokedTokenCopy
{
    internal static async Task RunAsync(MoveServers servers, TenantDatabaseMove finished, CancellationToken cancellationToken)
    {
        await DatabaseFence.RequireAsync(servers.Source, finished.Source, finished.Id, cancellationToken).ConfigureAwait(false);
        await DatabaseFence.RequireAsync(servers.Target, finished.Target, servers.Move.Id, cancellationToken).ConfigureAwait(false);
        var tokens = await DatabaseWindow.UseAsync(
            servers.Target, finished.Target, servers.Move.Id, inside => ReadAsync(inside, finished.Target, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (tokens.Count == 0)
            return;
        await DatabaseWindow.UseAsync(servers.Source, finished.Source, servers.Move.Id, async inside =>
        {
            if (!await HasTableAsync(inside, finished.Source, cancellationToken).ConfigureAwait(false))
                throw new TenancyException($"Database '{finished.Source.Name}' has no table for revoked tokens, so {tokens.Count} revoked tokens would work again.");
            return await inside.Sql.ExecuteAsync(
                "copy_add_revoked_tokens",
                cancellationToken,
                ("ids", tokens.Select(static token => token.Id).ToArray()),
                ("expiries", tokens.Select(static token => token.ExpiresAt).ToArray())).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Looks at the table and reads it at one point in time, in a transaction that can change nothing.</summary>
    private static async Task<List<(string Id, DateTime ExpiresAt)>> ReadAsync(ServerSession inside, TenantDatabase database, CancellationToken cancellationToken)
    {
        List<(string Id, DateTime ExpiresAt)> tokens = [];
        await inside.TransactionAsync(async () =>
        {
            await inside.ExecuteAsync("set transaction read only", cancellationToken).ConfigureAwait(false);
            if (await HasTableAsync(inside, database, cancellationToken).ConfigureAwait(false))
                tokens = await inside.Sql.ListAsync("copy_revoked_tokens", static reader => (reader.GetString(0), reader.GetDateTime(1)), cancellationToken).ConfigureAwait(false);
        }, IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        return tokens;
    }

    /// <summary>The cell owns this table, so it can add code that runs with the rights of the control login. The table of the framework has none.</summary>
    private static async Task<bool> HasTableAsync(ServerSession inside, TenantDatabase database, CancellationToken cancellationToken)
    {
        List<string> reasons =
        [
            .. await inside.ListAsync("copy_refused_token_table", cancellationToken).ConfigureAwait(false),
            .. await inside.ListAsync("copy_refused_token_columns", cancellationToken).ConfigureAwait(false),
        ];
        return reasons.Count == 0
            ? (await inside.Sql.ListAsync("copy_has_revoked_tokens", static reader => reader.GetBoolean(0), cancellationToken).ConfigureAwait(false)).Single()
            : throw new TenancyException(
                $"The table framework.revoked_tokens of database '{database.Name}' {string.Join(" and ", reasons)}. " +
                "The control tool does not use it, because that could run code of the tenant. Bring the table back to the form that the framework gave it.");
    }
}

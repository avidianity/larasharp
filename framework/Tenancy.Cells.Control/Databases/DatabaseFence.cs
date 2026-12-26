using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Closes a tenant database for its cell, and opens it again.</summary>
internal static class DatabaseFence
{
    /// <summary>Closes the source of a move. All changes happen in one transaction, so a failure leaves the tenant working.</summary>
    internal static async Task FenceAsync(MoveServers servers, CancellationToken cancellationToken)
    {
        var (server, database) = (servers.Source, servers.Move.Source);
        await server.ChangeAsync(async () =>
        {
            var state = await CheckAsync(server, servers.Move, cancellationToken).ConfigureAwait(false);
            await server.ExecuteAsync(
                $"revoke connect on database {ServerSession.Quote(database.Name)} from public, {ServerSession.Quote(database.Login)}", cancellationToken).ConfigureAwait(false);
            await CommentAsync(server, database.Name, state.Mark with { Current = DatabaseMark.Fenced(servers.Move.Id) }, cancellationToken).ConfigureAwait(false);
            if (!servers.IsBetweenServers)
                await AllowAsync(server, database.Name, allow: false, cancellationToken).ConfigureAwait(false);
            await RequireAsync(server, database, servers.Move.Id, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        await SessionEnd.ClearAsync(server, database.Name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks what the fence needs, and changes nothing.</summary>
    internal static async Task<DatabaseState> CheckAsync(ServerSession server, TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        var state = await DatabaseState.GetAsync(server, move.Source, cancellationToken).ConfigureAwait(false);
        RequireFree(state, move);
        await DatabaseLogin.RequireAsync(server, move.Source.Login, cancellationToken).ConfigureAwait(false);
        return state;
    }

    /// <summary>Refuses a move that was undone, a database that another move closed, and rights that a copy would lose.</summary>
    internal static void RequireFree(DatabaseState state, TenantDatabaseMove move)
    {
        if (state.Mark.Undone.Contains(move.Id))
            throw new TenancyException($"The move {move.Id:D} of database '{move.Source.Name}' was undone. Start a new move.");
        if (state.Mark.Current.Length > 0 && state.Mark.Current != DatabaseMark.Fenced(move.Id))
            throw new TenancyException($"Another move uses database '{move.Source.Name}' ({state.Mark.ShownCurrent}). Finish that move first.");
        if (state.Others.Length > 0 && state.Others != "PUBLIC")
            throw new TenancyException($"Other logins have rights on database '{move.Source.Name}', or a login may give them to others: {CellText.Clean(state.Others)}. Revoke that, because a copy does not have it.");
    }

    /// <summary>Proves that this move closed the database for every normal login.</summary>
    internal static async Task<DatabaseState> RequireAsync(ServerSession server, TenantDatabase database, Guid move, CancellationToken cancellationToken)
    {
        var state = await DatabaseState.GetAsync(server, database, cancellationToken).ConfigureAwait(false);
        if (state.Mark.Current != DatabaseMark.Fenced(move))
            throw new TenancyException($"This move did not close database '{database.Name}'.{(state.Mark.Current.Length > 0 ? $" Its comment says: {state.Mark.ShownCurrent}." : "")}");
        if (state.Others.Length > 0)
            throw new TenancyException($"Other logins have rights on database '{database.Name}': {CellText.Clean(state.Others)}. Revoke them, because a copy does not have them.");
        return state.CanConnect
            ? throw new TenancyException($"The login '{database.Login}' can still connect to database '{database.Name}'. Remove the role that gives it this right.")
            : state;
    }

    /// <summary>Closes the database also for the control login and proves that nobody is inside.</summary>
    internal static async Task CloseAsync(ServerSession server, TenantDatabase database, Guid move, CancellationToken cancellationToken)
    {
        await server.ChangeAsync(async () =>
        {
            await RequireAsync(server, database, move, cancellationToken).ConfigureAwait(false);
            await AllowAsync(server, database.Name, allow: false, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        await SessionEnd.ClearAsync(server, database.Name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens the source again, and notes that the move is over, so a late process cannot close it. It keeps a database open that is open.
    /// The fence took only the right to connect, so the login then has all its rights again.
    /// </summary>
    internal static Task OpenAsync(ServerSession server, TenantDatabaseMove move, CancellationToken cancellationToken) => server.ChangeAsync(async () =>
    {
        var database = move.Source;
        var state = await DatabaseState.GetAsync(server, database, cancellationToken).ConfigureAwait(false);
        if (!state.IsInUse)
        {
            await RequireAsync(server, database, move.Id, cancellationToken).ConfigureAwait(false);
            await AllowAsync(server, database.Name, allow: true, cancellationToken).ConfigureAwait(false);
            await server.ExecuteAsync($"grant connect on database {ServerSession.Quote(database.Name)} to {ServerSession.Quote(database.Login)}", cancellationToken).ConfigureAwait(false);
        }

        await CommentAsync(server, database.Name, state.Mark.End(move.Id), cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    internal static Task AllowAsync(ServerSession server, string name, bool allow, CancellationToken cancellationToken) =>
        server.ExecuteAsync($"alter database {ServerSession.Quote(name)} allow_connections {(allow ? "true" : "false")}", cancellationToken);

    internal static Task CommentAsync(ServerSession server, string name, DatabaseMark mark, CancellationToken cancellationToken) =>
        server.ExecuteAsync($"comment on database {ServerSession.Quote(name)} is {ServerSession.Literal(mark.Write())}", cancellationToken);
}

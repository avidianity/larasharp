using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>
/// Deletes a database. PostgreSQL cannot delete one in a transaction together with a check.
/// So it first gives the database a name that belongs to the move, together with the check, and then deletes only that name.
/// </summary>
internal static class DatabaseDrop
{
    /// <summary>Deletes the copy, complete or not. It refuses a database that this move did not make, or that the tenant uses.</summary>
    internal static async Task DropCopyAsync(ServerSession server, TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        await DropWorkAsync(server, move, cancellationToken).ConfigureAwait(false);
        await DropAsync(server, move.Target, move.DroppedCopyName, state =>
        {
            if (!DatabaseMark.IsCopy(state.Mark.Current, move.Id))
                throw new TenancyException($"Database '{move.Target.Name}' is not an unused copy of this move, so it stays. Its comment says: {(state.Mark.Current.Length > 0 ? state.Mark.ShownCurrent : "nothing about a move")}.");
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes the source, when the tenant has a complete database elsewhere.</summary>
    internal static async Task DropSourceAsync(MoveServers servers, CancellationToken cancellationToken)
    {
        var move = servers.Move;
        var target = await DatabaseState.GetAsync(servers.Target, move.Target, cancellationToken).ConfigureAwait(false);
        if (!target.IsInUse)
            throw new TenancyException($"The tenant does not use database '{move.Target.Name}', so the old database '{move.Source.Name}' stays.{(target.Mark.Current.Length > 0 ? $" Its comment says: {target.Mark.ShownCurrent}." : "")}");
        await DropAsync(servers.Source, move.Source, move.DroppedSourceName, state =>
        {
            if (state.Mark.Current != DatabaseMark.Fenced(move.Id) || state.CanConnect)
                throw new TenancyException($"This move did not close database '{move.Source.Name}', so it stays.");
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes an unfinished copy, and then the login that restored it.</summary>
    internal static async Task DropWorkAsync(ServerSession server, TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        await DropOwnAsync(server, move.WorkName, cancellationToken).ConfigureAwait(false);
        await RestoreLogin.DropAsync(server, move.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a database whose name belongs to the move.</summary>
    internal static async Task DropOwnAsync(ServerSession server, string name, CancellationToken cancellationToken)
    {
        if (await DatabaseState.FindAsync(server, name, "", cancellationToken).ConfigureAwait(false) is null)
            return;
        await DatabaseFence.AllowAsync(server, name, allow: false, cancellationToken).ConfigureAwait(false);
        await SessionEnd.ClearAsync(server, name, cancellationToken).ConfigureAwait(false);
        await server.ExecuteAsync($"drop database {ServerSession.Quote(name)}", cancellationToken).ConfigureAwait(false);
    }

    private static async Task DropAsync(
        ServerSession server, TenantDatabase database, string droppedName, Action<DatabaseState> check, CancellationToken cancellationToken)
    {
        await DropOwnAsync(server, droppedName, cancellationToken).ConfigureAwait(false);
        if (await DatabaseState.FindAsync(server, database.Name, database.Login, cancellationToken).ConfigureAwait(false) is null)
            return;
        await CheckAndRunAsync($"alter database {ServerSession.Quote(database.Name)} allow_connections false").ConfigureAwait(false);
        await SessionEnd.ClearAsync(server, database.Name, cancellationToken).ConfigureAwait(false);
        await CheckAndRunAsync($"alter database {ServerSession.Quote(database.Name)} rename to {ServerSession.Quote(droppedName)}").ConfigureAwait(false);
        await DropOwnAsync(server, droppedName, cancellationToken).ConfigureAwait(false);

        Task CheckAndRunAsync(string statement) => server.ChangeAsync(async () =>
        {
            check(await DatabaseState.GetAsync(server, database, cancellationToken).ConfigureAwait(false));
            await server.ExecuteAsync(statement, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }
}

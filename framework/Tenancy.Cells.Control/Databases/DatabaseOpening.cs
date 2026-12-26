using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Lets the new cell into the copy: for a short time to prepare it, and for good after the switch.</summary>
internal static class DatabaseOpening
{
    /// <summary>The way out must also work after the caller cancelled, so it has a limit of its own.</summary>
    private static readonly TimeSpan CloseLimit = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gives the login of the new cell its rights, runs the work of the caller, and takes the rights away again, also after a failure.
    /// It closes the copy first, so nothing from an attempt that was killed still works in it.
    /// </summary>
    internal static async Task PrepareAsync(
        ServerSession server, TenantDatabaseMove move, Func<CancellationToken, Task> prepare, TimeSpan limit, CancellationToken cancellationToken)
    {
        await CloseAsync(server, move, cancellationToken).ConfigureAwait(false);
        try
        {
            await server.ChangeAsync(async () =>
            {
                var state = await RequireCopyAsync(server, move, cancellationToken).ConfigureAwait(false);
                await GrantAsync(server, move.Target, state, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            await RunAsync(move, prepare, limit, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await TryCloseAsync(server, move).ConfigureAwait(false);
            throw;
        }

        using var closing = new CancellationTokenSource(CloseLimit);
        await CloseAsync(server, move, closing.Token).ConfigureAwait(false);
    }

    /// <summary>Gives the login the rights that it had on the source, and ends the move for this database, in one transaction.</summary>
    internal static Task KeepAsync(ServerSession server, TenantDatabaseMove move, CancellationToken cancellationToken) => server.ChangeAsync(async () =>
    {
        var state = await DatabaseState.GetAsync(server, move.Target, cancellationToken).ConfigureAwait(false);
        if (state.IsInUse)
            return;
        if (!DatabaseMark.IsCopy(state.Mark.Current, move.Id) || !state.IsOpen)
            throw new TenancyException($"Database '{move.Target.Name}' is not a complete copy of this move.");
        await GrantAsync(server, move.Target, state, cancellationToken).ConfigureAwait(false);
        await DatabaseFence.CommentAsync(server, move.Target.Name, state.Mark with { Current = "" }, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    /// <summary>Runs the work, and stops to wait for it at the limit, also when the work ignores its token.</summary>
    private static async Task RunAsync(TenantDatabaseMove move, Func<CancellationToken, Task> prepare, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(limit);
        try
        {
            await prepare(stop.Token).WaitAsync(stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TenancyException($"The preparation of database '{move.Target.Name}' took longer than {limit}. The database is closed again.", error);
        }
    }

    private static Task GrantAsync(ServerSession server, TenantDatabase database, DatabaseState state, CancellationToken cancellationToken) =>
        server.ExecuteAsync($"grant {state.Rights} on database {ServerSession.Quote(database.Name)} to {ServerSession.Quote(database.Login)}", cancellationToken);

    /// <summary>Takes the rights first and ends the sessions then, so a session that starts in between ends too. Then it proves both.</summary>
    private static async Task CloseAsync(ServerSession server, TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        await server.ChangeAsync(async () =>
        {
            await RequireCopyAsync(server, move, cancellationToken).ConfigureAwait(false);
            await server.ExecuteAsync(
                $"revoke all on database {ServerSession.Quote(move.Target.Name)} from public, {ServerSession.Quote(move.Target.Login)}", cancellationToken).ConfigureAwait(false);
            var state = await RequireCopyAsync(server, move, cancellationToken).ConfigureAwait(false);
            if (state.IsReachable)
                throw new TenancyException($"The login '{move.Target.Login}' or another one still has rights on database '{move.Target.Name}'. Remove the role that gives them.{(state.Others.Length > 0 ? $" Other logins: {CellText.Clean(state.Others)}." : "")}");
        }, cancellationToken).ConfigureAwait(false);
        await SessionEnd.ClearAsync(server, move.Target.Name, cancellationToken).ConfigureAwait(false);
    }

    private static async Task TryCloseAsync(ServerSession server, TenantDatabaseMove move)
    {
        using var closing = new CancellationTokenSource(CloseLimit);
        try
        {
            await CloseAsync(server, move, closing.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is Npgsql.NpgsqlException or TenancyException or OperationCanceledException)
        {
            // The first failure explains more, and the next attempt and the way back both work with an open copy.
        }
    }

    private static async Task<DatabaseState> RequireCopyAsync(ServerSession server, TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        var state = await DatabaseState.GetAsync(server, move.Target, cancellationToken).ConfigureAwait(false);
        return DatabaseMark.IsCopy(state.Mark.Current, move.Id) && state.IsOpen
            ? state
            : throw new TenancyException($"Database '{move.Target.Name}' is not an unused copy of this move.");
    }
}

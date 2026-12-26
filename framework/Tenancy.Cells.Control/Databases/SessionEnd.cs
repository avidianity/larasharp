using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Ends sessions, and proves that they are gone.</summary>
internal static class SessionEnd
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    /// <summary>Ends what an earlier process of the same move still runs, for example a dump whose process was killed.</summary>
    internal static Task TakeOverAsync(ServerSession server, Guid move, CancellationToken cancellationToken) => EndAsync(
        server, "an earlier step of the same move", token => ListAsync(server, "copy_older_sessions", isComplete: true, ("application", ServerSession.NameOf(move)), token), cancellationToken);

    /// <summary>Ends all sessions of a login in every database. New ones must be impossible already, or this can fail.</summary>
    internal static Task EndLoginAsync(ServerSession server, string login, CancellationToken cancellationToken) => EndAsync(
        server, "the server of the copy", token => ListAsync(server, "copy_login_sessions", isComplete: true, ("login", login), token), cancellationToken);

    /// <summary>Ends all sessions of a database, and refuses its prepared transactions. New ones must be impossible already, or this can fail.</summary>
    internal static async Task ClearAsync(ServerSession server, string database, CancellationToken cancellationToken)
    {
        await EndAsync(server, $"database '{database}'", token => FindAsync(server, database, token), cancellationToken).ConfigureAwait(false);
        if (await server.ListAsync("copy_prepared", cancellationToken, ("name", database)).ConfigureAwait(false) is [var first, ..])
            throw new TenancyException($"Database '{database}' has the prepared transaction '{CellText.Clean(first)}'. Commit it or roll it back, and then start the move again.");
    }

    /// <summary>
    /// Looks for starting sessions first, because each one becomes a complete session before it leaves that list.
    /// PostgreSQL lets only an administrator end a session that has no login yet, and it can also be autovacuum. It is over in a moment.
    /// </summary>
    private static async Task<List<(int Id, string Login, bool IsComplete)>> FindAsync(ServerSession server, string database, CancellationToken cancellationToken)
    {
        var starting = await ListAsync(server, "copy_starting_sessions", isComplete: false, ("name", database), cancellationToken).ConfigureAwait(false);
        var complete = await ListAsync(server, "copy_sessions", isComplete: true, ("name", database), cancellationToken).ConfigureAwait(false);
        return [.. complete, .. starting];
    }

    private static Task<List<(int Id, string Login, bool IsComplete)>> ListAsync(
        ServerSession server, string query, bool isComplete, (string, object?) subject, CancellationToken cancellationToken) =>
        server.Sql.ListAsync(
            query, reader => (reader.GetInt32(0), CellText.Clean(reader.GetString(1)), isComplete), cancellationToken, subject, ("own", (int[])[server.Server.ProcessId]));

    private static async Task EndAsync(
        ServerSession server, string subject, Func<CancellationToken, Task<List<(int Id, string Login, bool IsComplete)>>> find, CancellationToken cancellationToken)
    {
        var startedAt = TimeProvider.System.GetTimestamp();
        while (await find(cancellationToken).ConfigureAwait(false) is [_, ..] sessions)
        {
            if (TimeProvider.System.GetElapsedTime(startedAt) > Limit)
                throw new TenancyException($"The session of the login '{sessions[0].Login}' in {subject} does not end. Stop that program, and then start the move again.");
            foreach (var session in sessions.Where(static found => found.IsComplete))
                await EndAsync(server, subject, session, cancellationToken).ConfigureAwait(false);
            await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task EndAsync(ServerSession server, string subject, (int Id, string Login, bool IsComplete) session, CancellationToken cancellationToken)
    {
        try
        {
            await server.Sql.ExecuteAsync("copy_end_session", cancellationToken, ("pid", session.Id)).ConfigureAwait(false);
        }
        catch (PostgresException refusal) when (refusal.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new TenancyException(
                $"The control login may not end the session of the login '{session.Login}' in {subject}. Stop that program, and then start the move again.", refusal);
        }
    }
}

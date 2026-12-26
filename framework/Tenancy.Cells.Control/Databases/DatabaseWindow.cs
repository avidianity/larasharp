using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Reads or writes inside a tenant database, also when it is closed.</summary>
internal static class DatabaseWindow
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>Runs work with a session inside the database.</summary>
    internal static async Task<T> UseAsync<T>(
        ServerSession server, TenantDatabase database, Guid move, Func<ServerSession, Task<T>> work, CancellationToken cancellationToken)
    {
        var result = default(T)!;
        await OpenAsync(server, database, async () =>
        {
            var inside = await ServerSession.OpenAsync(database.Server, move, cancellationToken).ConfigureAwait(false);
            await using var lifetime = inside.ConfigureAwait(false);
            result = await work(inside).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Lets the control login into a closed database for a short time. The login of the cell has no right to connect meanwhile.
    /// A kill leaves the database open for the control login only, and the next step closes it.
    /// </summary>
    internal static async Task OpenAsync(ServerSession server, TenantDatabase database, Func<Task> work, CancellationToken cancellationToken)
    {
        var state = await DatabaseState.GetAsync(server, database, cancellationToken).ConfigureAwait(false);
        if (state.IsOpen)
        {
            await work().ConfigureAwait(false);
            return;
        }

        await DatabaseFence.AllowAsync(server, database.Name, allow: true, cancellationToken).ConfigureAwait(false);
        try
        {
            await work().ConfigureAwait(false);
        }
        catch
        {
            await TryCloseAsync(server, database.Name).ConfigureAwait(false);
            throw;
        }

        await DatabaseFence.AllowAsync(server, database.Name, allow: false, cancellationToken).ConfigureAwait(false);
        await SessionEnd.ClearAsync(server, database.Name, cancellationToken).ConfigureAwait(false);
    }

    private static async Task TryCloseAsync(ServerSession server, string name)
    {
        using var limit = new CancellationTokenSource(Limit);
        try
        {
            await DatabaseFence.AllowAsync(server, name, allow: false, limit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is NpgsqlException or TenancyException or OperationCanceledException)
        {
            // The first failure explains more, and the next step closes the database.
        }
    }
}

using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases.Moves;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Moves tenant databases with PostgreSQL. Each call opens its own sessions, and leaves none behind.</summary>
internal sealed class TenantDatabaseCopy(DatabaseTools tools) : ITenantDatabaseCopy
{
    public async Task<DatabaseCopyReport> InspectAsync(TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        var servers = await MoveServers.OpenAsync(move, cancellationToken).ConfigureAwait(false);
        await using var lifetime = servers.ConfigureAwait(false);
        return await DatabaseInspection.RunAsync(servers, tools, cancellationToken).ConfigureAwait(false);
    }

    public Task CheckFenceAsync(TenantDatabaseMove move, CancellationToken cancellationToken) =>
        WithServerAsync(move.Source, move, server => DatabaseFence.CheckAsync(server, move, cancellationToken), cancellationToken);

    public Task FenceAsync(TenantDatabaseMove move, CancellationToken cancellationToken) =>
        WithServersAsync(move, servers => DatabaseFence.FenceAsync(servers, cancellationToken), cancellationToken);

    public Task CopyAsync(TenantDatabaseMove move, CancellationToken cancellationToken) =>
        WithServersAsync(move, servers => new DatabaseCopier(tools).CopyAsync(servers, cancellationToken), cancellationToken);

    public Task CheckAsync(TenantDatabaseMove move, CancellationToken cancellationToken) =>
        WithServersAsync(move, servers => DatabaseCheck.RunAsync(servers, cancellationToken), cancellationToken);

    public Task PrepareAsync(TenantDatabaseMove move, Func<CancellationToken, Task> prepare, TimeSpan limit, CancellationToken cancellationToken) =>
        WithServerAsync(move.Target, move, server => DatabaseOpening.PrepareAsync(server, move, prepare, limit, cancellationToken), cancellationToken);

    public Task KeepAsync(TenantDatabaseMove move, CancellationToken cancellationToken) =>
        WithServerAsync(move.Target, move, server => DatabaseOpening.KeepAsync(server, move, cancellationToken), cancellationToken);

    public Task UndoAsync(TenantDatabaseMove move, CancellationToken cancellationToken) => WithServersAsync(move, servers =>
    {
        DumpFolder.Delete(tools.DumpRoot, move.Id);
        return DatabaseUndo.RunAsync(servers, cancellationToken);
    }, cancellationToken);

    public Task OpenAsync(TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        DumpFolder.Delete(tools.DumpRoot, move.Id);
        return WithServerAsync(move.Source, move, server => DatabaseFence.OpenAsync(server, move, cancellationToken), cancellationToken);
    }

    public Task DropCopyAsync(TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        DumpFolder.Delete(tools.DumpRoot, move.Id);
        return WithServerAsync(move.Target, move, server => DatabaseDrop.DropCopyAsync(server, move, cancellationToken), cancellationToken);
    }

    public Task DropSourceAsync(TenantDatabaseMove move, CancellationToken cancellationToken) =>
        WithServersAsync(move, servers => DatabaseDrop.DropSourceAsync(servers, cancellationToken), cancellationToken);

    public Task CopyRevocationsAsync(TenantDatabaseMove finished, Guid back, CancellationToken cancellationToken) =>
        WithServersAsync(finished with { Id = back }, servers => RevocationCopy.RunAsync(servers, finished, cancellationToken), cancellationToken);

    private static async Task WithServersAsync(TenantDatabaseMove move, Func<MoveServers, Task> work, CancellationToken cancellationToken)
    {
        var servers = await MoveServers.OpenAsync(move, cancellationToken).ConfigureAwait(false);
        await using var lifetime = servers.ConfigureAwait(false);
        await work(servers).ConfigureAwait(false);
    }

    private static async Task WithServerAsync(
        TenantDatabase database, TenantDatabaseMove move, Func<ServerSession, Task> work, CancellationToken cancellationToken)
    {
        var server = await MoveServers.OpenOneAsync(database, move.Id, cancellationToken).ConfigureAwait(false);
        await using var lifetime = server.ConfigureAwait(false);
        await work(server).ConfigureAwait(false);
    }
}

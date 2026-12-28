using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Tells the central database each second that this process runs, which tenants it knows, and for which it works.
/// A process confirms a new revision only after its gate uses it, together with the work that was admitted before.
/// </summary>
internal sealed partial class CellHeart(
    CellDirectory directory,
    CellGate gate,
    CellProcess process,
    TenantConnections connections,
    TenantDatabasePool pool,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<CellHeart> logger) : IAsyncDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private readonly CancellationTokenSource stopped = new();
    private readonly SemaphoreSlim beating = new(1);
    private Guid cell;
    private Guid? seenRevision;
    private bool isLost;
    private bool hasSeenStop;
    private bool isRemoved;
    private Task? loop;

    /// <summary>Reads the tenants of the cell before the process accepts work, and starts the heartbeat.</summary>
    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        var found = await directory.FindAsync(process.Cell, cancellationToken).ConfigureAwait(false)
            ?? throw new TenancyException($"There is no cell '{process.Cell}'. Correct APP_INSTANCE, or create the cell first.");
        if (found.IsRetired)
            throw new TenancyException($"Cell '{process.Cell}' is retired, and its name is not used again. Set APP_INSTANCE to another cell.");
        if (!string.Equals(found.DatabaseServer, connections.Server, StringComparison.OrdinalIgnoreCase))
            throw new TenancyException(WrongServer(found.DatabaseServer));
        cell = found.Id;
        await directory.RemoveLostAsync(cell, cancellationToken).ConfigureAwait(false);
        try
        {
            await BeatAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The first heartbeat may have worked, and nobody else removes the row of a process that did not start.
            await RemoveAsync().ConfigureAwait(false);
            throw;
        }

        loop = DetachedFlow.Run(RunAsync);
    }

    /// <summary>
    /// Reports the state, and reads the tenants again when the routing changed.
    /// New work is allowed again only after the gate uses the revision that the database has.
    /// </summary>
    internal async Task BeatAsync(CancellationToken cancellationToken)
    {
        await beating.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var startedAt = time.GetTimestamp();
            if (await ReportAsync(cancellationToken).ConfigureAwait(false) == seenRevision)
            {
                gate.Renew(startedAt);
                await CloseLeftDatabasesAsync().ConfigureAwait(false);
                return;
            }

            var map = await directory.ReadMapAsync(cell, cancellationToken).ConfigureAwait(false);
            gate.Replace(map.Tenants);
            gate.Renew(startedAt);
            seenRevision = map.Revision;
            await ReportAsync(cancellationToken).ConfigureAwait(false);
            await CloseLeftDatabasesAsync().ConfigureAwait(false);
        }
        finally
        {
            beating.Release();
        }
    }

    /// <summary>
    /// Closes the connections to databases that the cell does not serve now. A move ends these sessions on the server,
    /// so a tenant that comes back would else meet dead connections. Each heartbeat does it, because older work can still use a database.
    /// </summary>
    private Task CloseLeftDatabasesAsync() => pool.CloseUnusedAsync((tenant, database) => !gate.Serves(tenant, database));

    /// <summary>
    /// Refuses new work and removes this process, unless work for a tenant still runs. The end of the host tries again when this fails.
    /// It takes no token, because the row must go also when the time of the host to stop has passed. The connection has short limits.
    /// </summary>
    internal async Task StopAsync()
    {
        if (loop is null || isRemoved)
            return;
        await stopped.CancelAsync().ConfigureAwait(false);
        await loop.ConfigureAwait(false);
        if (gate.Close().Count == 0)
            isRemoved = await RemoveAsync().ConfigureAwait(false);
        else
            await EndAsync(() => ReportAsync(CancellationToken.None)).ConfigureAwait(false);
    }

    /// <summary>Also removes the process of a host that did not start completely, which nobody stops, and one whose last work ended after the stop.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        stopped.Dispose();
        beating.Dispose();
    }

    /// <summary>A wrong server can hold an old copy of a tenant database, so the process must not use it.</summary>
    private string WrongServer(string? expected) => expected is null
        ? $"Cell '{process.Cell}' keeps its tenant databases on the server of the central database. Remove TENANCY_DB_HOST and TENANCY_DB_PORT."
        : $"Cell '{process.Cell}' keeps its tenant databases on server '{expected}'. Set TENANCY_DB_HOST and TENANCY_DB_PORT to that server.";

    private Task<bool> RemoveAsync() => EndAsync(() => directory.RemoveAsync(process, CancellationToken.None));

    /// <summary>Reports the end of the process, and returns whether that worked. An error must not hide why the process ends.</summary>
    private async Task<bool> EndAsync(Func<Task> report)
    {
        try
        {
            await report().ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            RemovalFailed(logger, process.Cell, error);
            return false;
        }
    }

    private Task<Guid> ReportAsync(CancellationToken cancellationToken) => directory.BeatAsync(
        cell, process, new CellState(seenRevision, gate.Busy, stopped.IsCancellationRequested || lifetime.ApplicationStopping.IsCancellationRequested), cancellationToken);

    private async Task RunAsync()
    {
        while (await WaitAsync().ConfigureAwait(false))
        {
            try
            {
                await BeatAsync(stopped.Token).ConfigureAwait(false);
                if (isLost)
                    Found(logger, process.Cell);
                isLost = false;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A heartbeat that the end of the process interrupts is not a lost database.
                if (!isLost && !stopped.IsCancellationRequested)
                    Lost(logger, process.Cell, error);
                isLost = true;
            }
        }
    }

    /// <summary>Waits for the next heartbeat. One comes at once when the process begins to stop, also when that happened during the last heartbeat.</summary>
    private async Task<bool> WaitAsync()
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(
            stopped.Token, hasSeenStop ? CancellationToken.None : lifetime.ApplicationStopping);
        await Task.Delay(Interval, time, wake.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        hasSeenStop = lifetime.ApplicationStopping.IsCancellationRequested;
        return !stopped.IsCancellationRequested;
    }

    [LoggerMessage(LogLevel.Information, "Cell {Cell} reaches the central database again.")]
    private static partial void Found(ILogger logger, string cell);

    [LoggerMessage(LogLevel.Warning, "Cell {Cell} cannot reach the central database. It takes no new work for tenants 15 seconds after the last answer, and tries again every second.")]
    private static partial void Lost(ILogger logger, string cell, Exception error);

    [LoggerMessage(LogLevel.Warning, "Cell {Cell} could not report that this process ended.")]
    private static partial void RemovalFailed(ILogger logger, string cell, Exception error);
}

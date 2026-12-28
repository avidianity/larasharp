using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Tenancy.Cells;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>
/// Reads the routes each second, and tells the central database which revision this router uses.
/// It also ends the router in order: the readiness route fails, the requests finish, and then the row of the process goes.
/// </summary>
internal sealed partial class RouterHeart(
    CellDirectory directory,
    RouteTable table,
    CellProcess process,
    RouterSettings settings,
    TimeProvider time,
    ILogger<RouterHeart> logger) : IHostedLifecycleService, IAsyncDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private readonly CancellationTokenSource stopped = new();
    private readonly CancellationTokenSource closing = new();
    private IReadOnlyCollection<string> unusable = [];
    private bool hasRemovedLost;
    private bool isLost;
    private Task? loop;

    /// <summary>Gets the signal to end connections that never end alone. The client then connects again through another router.</summary>
    internal CancellationToken Closing => closing.Token;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Does not wait for the central database, so a router can start without it and answers 503 until then.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        loop = DetachedFlow.Run(RunAsync);
        return Task.CompletedTask;
    }

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs before the server stops to accept requests, so the load balancer has time to see the readiness route fail.</summary>
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        table.Stop();
        await Task.Delay(settings.StopDelay, time, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await closing.CancelAsync().ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs after the server finished its requests, or after the time for them passed.</summary>
    public Task StoppedAsync(CancellationToken cancellationToken) => EndAsync();

    /// <summary>Also removes the row of a host that did not start completely, which nobody stops.</summary>
    public async ValueTask DisposeAsync()
    {
        await EndAsync().ConfigureAwait(false);
        stopped.Dispose();
        closing.Dispose();
    }

    /// <summary>
    /// Uses the routes of the central database first, and only then confirms their revision.
    /// Control does not wait for a router without a fresh report, so the routes can change between the first reading and the first report.
    /// After that report, control sees the router and waits for it before it relies on any later change.
    /// So the second reading contains every change that control did not wait for, and two readings are enough even when the routes change all the time.
    /// </summary>
    internal async Task BeatAsync(CancellationToken cancellationToken)
    {
        var startedAt = time.GetTimestamp();
        if (!await ReadAndReportAsync(cancellationToken).ConfigureAwait(false) || table.Current is null)
            await ReadAndReportAsync(cancellationToken).ConfigureAwait(false);
        table.Renew(startedAt);
        if (hasRemovedLost)
            return;
        await directory.RemoveLostAsync(null, cancellationToken).ConfigureAwait(false);
        hasRemovedLost = true;
    }

    /// <summary>Returns whether the routes were still the current ones when the central database got the report.</summary>
    private async Task<bool> ReadAndReportAsync(CancellationToken cancellationToken)
    {
        var map = RouteMap.From(await directory.ReadRoutesAsync(cancellationToken).ConfigureAwait(false)) ?? throw CellDirectory.NoRouting();
        table.Replace(map);
        foreach (var address in map.Unusable.Except(unusable, StringComparer.Ordinal))
            AddressUnusable(logger, address);
        unusable = map.Unusable;
        var current = await directory.BeatAsync(null, process, new CellState(map.Revision, [], table.IsStopping), cancellationToken).ConfigureAwait(false);
        return current == map.Revision;
    }

    private async Task RunAsync()
    {
        while (!stopped.IsCancellationRequested)
        {
            try
            {
                await BeatAsync(stopped.Token).ConfigureAwait(false);
                if (isLost)
                    Found(logger);
                isLost = false;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A query that the end of the process interrupts is not a lost database.
                if (!isLost && !stopped.IsCancellationRequested)
                    Lost(logger, error);
                isLost = true;
            }

            await Task.Delay(Interval, time, stopped.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Takes no token, because the row must go also when the time to stop has passed. The connection has short limits.</summary>
    private async Task EndAsync()
    {
        if (loop is null)
            return;
        await stopped.CancelAsync().ConfigureAwait(false);
        await loop.ConfigureAwait(false);
        loop = null;
        try
        {
            await directory.RemoveAsync(process, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            RemovalFailed(logger, error);
        }
    }

    [LoggerMessage(LogLevel.Information, "The router reaches the central database again.")]
    private static partial void Found(ILogger logger);

    [LoggerMessage(LogLevel.Warning, "The router cannot read the routes or report to the central database. It answers 503 15 seconds after its last report, and tries again every second.")]
    private static partial void Lost(ILogger logger, Exception error);

    [LoggerMessage(LogLevel.Warning, "The address '{Address}' in 'framework.cells.api_url' is not usable, so the router sends no requests to this cell. Write an address like 'http://10.0.0.5:5000'.")]
    private static partial void AddressUnusable(ILogger logger, string address);

    [LoggerMessage(LogLevel.Warning, "The router could not report that this process ended.")]
    private static partial void RemovalFailed(ILogger logger, Exception error);
}

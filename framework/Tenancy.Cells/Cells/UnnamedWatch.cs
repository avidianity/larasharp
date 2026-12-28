using Larasharp.Framework.Foundation.Isolation;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Stops a process without a name after the first cell appears, because the process would go on to serve the tenants of every cell.
/// The start refuses such a process, but this one started before.
/// </summary>
internal sealed partial class UnnamedWatch(
    UnnamedCheck check, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<UnnamedWatch> logger) : IAsyncDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMinutes(1);

    /// <summary>The limit for one check. The application can allow its own queries much more time, and this process works all the while.</summary>
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(3);

    /// <summary>A migration locks the table of the cells for a moment, but nothing has to lock it for this long.</summary>
    private static readonly TimeSpan UnreadableLimit = TimeSpan.FromMinutes(1);
    private readonly CancellationTokenSource stopped = new();
    private long? reportedAt;
    private long? unreadableSince;
    private Task loop = Task.CompletedTask;

    internal void Start() => loop = DetachedFlow.Run(RunAsync);

    internal async Task StopAsync()
    {
        await stopped.CancelAsync().ConfigureAwait(false);
        await loop.ConfigureAwait(false);
    }

    /// <summary>Also ends the loop of a host that did not start completely, which nobody stops.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        stopped.Dispose();
    }

    private async Task RunAsync()
    {
        while (true)
        {
            await Task.Delay(Interval, time, stopped.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (stopped.IsCancellationRequested)
                return;
            if (await FindReasonAsync().ConfigureAwait(false) is not { } reason)
                continue;
            Found(logger, reason);
            lifetime.StopApplication();
            return;
        }
    }

    /// <summary>
    /// A check without an answer proves nothing, and a lost database must not stop an application that never used cells.
    /// When the database says that the table of the cells exists and then does not let this process read it, there may be cells.
    /// The lookup of tenants can work all the while, so the process stops when this lasts.
    /// </summary>
    private async Task<string?> FindReasonAsync()
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
            limit.CancelAfter(CheckLimit);
            var reason = await check.FindReasonAsync(limit.Token).ConfigureAwait(false);
            unreadableSince = null;
            if (reportedAt is not null)
                Answered(logger);
            reportedAt = null;
            return reason;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (stopped.IsCancellationRequested)
                return null;
            if (HasBeenUnreadable())
                return UnnamedCheck.Unreadable;
            if (reportedAt is { } last && time.GetElapsedTime(last) < ReportInterval)
                return null;
            Unanswered(logger, error);
            reportedAt = time.GetTimestamp();
            return null;
        }
    }

    /// <summary>Counts only failed checks in a row that found the table. A lost database starts the count again.</summary>
    private bool HasBeenUnreadable()
    {
        unreadableSince = check.HasTables ? unreadableSince ?? time.GetTimestamp() : null;
        return unreadableSince is { } since && time.GetElapsedTime(since) >= UnreadableLimit;
    }

    [LoggerMessage(LogLevel.Critical, "This process stops. {Reason}")]
    private static partial void Found(ILogger logger, string reason);

    [LoggerMessage(LogLevel.Information, "The application can look for cells again.")]
    private static partial void Answered(ILogger logger);

    [LoggerMessage(LogLevel.Warning, "The application cannot look for cells in the central database. It continues, and tries again every 5 seconds.")]
    private static partial void Unanswered(ILogger logger, Exception error);
}

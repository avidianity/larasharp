using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Stops a process without a name after the first cell appears, because the process would go on to serve the tenants of every cell.
/// The start refuses such a process, but this one started before.
/// </summary>
internal sealed partial class UnnamedWatch(
    CellDirectory directory, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<UnnamedWatch> logger) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource stopped = new();
    private Task loop = Task.CompletedTask;

    internal void Start() => loop = DetachedFlow.Run(RunAsync);

    internal async Task StopAsync()
    {
        await stopped.CancelAsync().ConfigureAwait(false);
        await loop.ConfigureAwait(false);
    }

    public void Dispose() => stopped.Dispose();

    private async Task RunAsync()
    {
        do
        {
            await Task.Delay(Interval, time, stopped.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (stopped.IsCancellationRequested)
                return;
        }
        while (!await FindCellAsync().ConfigureAwait(false));

        Found(logger);
        lifetime.StopApplication();
    }

    private async Task<bool> FindCellAsync()
    {
        try
        {
            return await directory.HasCellsAsync(stopped.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // An application without cells must survive a lost database as before, and the next check comes soon.
            return false;
        }
    }

    [LoggerMessage(LogLevel.Critical, "The central database has cells now, so this process stops. Set APP_INSTANCE to the name of the cell that this installation runs.")]
    private static partial void Found(ILogger logger);
}

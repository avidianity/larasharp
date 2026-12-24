using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Scheduling;

/// <summary>Runs the hooks of a scheduled task, and logs a failing hook instead of stopping the others.</summary>
internal static class ScheduleHooks
{
    public static async Task RunAsync<THook>(
        IEnumerable<THook> hooks, Func<THook, Task> run, ILogger logger, string task, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        foreach (var hook in hooks)
        {
            try
            {
                await run(hook).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                JobsLog.ScheduleFailed(logger, task, instant, error);
            }
        }
    }
}

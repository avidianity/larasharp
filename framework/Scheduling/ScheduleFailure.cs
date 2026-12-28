using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Scheduling;

/// <summary>Shows one safe line per task and reports every failed operation, including its hooks.</summary>
internal sealed class ScheduleFailure(QueueManager queue, IApplicationExceptionHandler? handler, ScheduledJob job, DateTimeOffset tick)
{
    internal bool Failed { get; private set; }

    internal static Task ReportAsync(QueueManager queue, Exception error, IApplicationExceptionHandler? handler = null) =>
        ExceptionReporting.ReportSafelyAsync(queue.Jobs.Services, handler, queue.ScheduledJobs.Logger, "scheduler", error, CancellationToken.None);

    internal async Task ReportAsync(Exception error)
    {
        if (!Failed)
        {
            Failed = true;
            await ScheduleOutput.FailedAsync(job).ConfigureAwait(false);
        }
        var runtime = queue.ScheduledJobs;
        await ReportAsync(queue, error, handler).ConfigureAwait(false);
        ScheduleLog.ScheduleFailed(runtime.Logger, job.CommandName ?? job.Name, tick, error);
    }
}

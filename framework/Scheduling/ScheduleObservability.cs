using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Scheduling.Events;

namespace Larasharp.Framework.Scheduling;

internal static class ScheduleObservability
{
    internal const string InterruptKey = "schedule:interrupt";

    public static async Task<long?> ReadInterruptAsync(QueueManager queue, CancellationToken cancellationToken)
    {
        try
        {
            return await queue.Runtime.Atomics.GetAsync(InterruptKey, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            JobsLog.ScheduleFailed(queue.Runtime.Logger, InterruptKey, queue.Runtime.Time.GetUtcNow(), error);
            return null;
        }
    }

    public static async Task<bool> IsInterruptedAsync(QueueManager queue, long? baseline, CancellationToken cancellationToken)
    {
        var current = await ReadInterruptAsync(queue, cancellationToken).ConfigureAwait(false);
        return current is not null && current != baseline;
    }

    public static Task NotifyStartingAsync(
        QueueManager queue, ScheduledJob job, DateTimeOffset tick, CancellationToken cancellationToken) =>
        NotifyAsync(queue, job, tick, (observer, token) =>
            observer.OnTaskStartingAsync(new ScheduledTaskStartingEvent(job.Name, job.DisplayExpression, tick), token), cancellationToken);

    public static Task NotifyFinishedAsync(
        QueueManager queue, ScheduledJob job, DateTimeOffset tick, TimeSpan runtime, CancellationToken cancellationToken) =>
        NotifyAsync(queue, job, tick, (observer, token) =>
            observer.OnTaskFinishedAsync(new ScheduledTaskFinishedEvent(job.Name, job.DisplayExpression, tick, runtime), token), cancellationToken);

    public static Task NotifySkippedAsync(
        QueueManager queue, ScheduledJob job, DateTimeOffset tick, string reason, CancellationToken cancellationToken) =>
        NotifyAsync(queue, job, tick, (observer, token) =>
            observer.OnTaskSkippedAsync(new ScheduledTaskSkippedEvent(job.Name, job.DisplayExpression, tick, reason), token), cancellationToken);

    public static Task NotifyFailedAsync(
        QueueManager queue, ScheduledJob job, DateTimeOffset tick, TimeSpan runtime, Exception exception, CancellationToken cancellationToken) =>
        NotifyAsync(queue, job, tick, (observer, token) =>
            observer.OnTaskFailedAsync(new ScheduledTaskFailedEvent(job.Name, job.DisplayExpression, tick, runtime, exception), token), cancellationToken);

    internal const int MaxCatchUpMinutes = 60;

    public static DateTimeOffset FloorMinute(DateTimeOffset time) =>
        new(time.Year, time.Month, time.Day, time.Hour, time.Minute, 0, TimeSpan.Zero);

    public static DateTimeOffset ResolveWorkMinute(DateTimeOffset currentMinute, DateTimeOffset? nextMinute)
    {
        if (nextMinute is null || currentMinute <= nextMinute.Value)
            return currentMinute;
        var earliest = currentMinute.AddMinutes(-MaxCatchUpMinutes);
        return nextMinute.Value < earliest ? earliest : nextMinute.Value;
    }

    public static ValueTask<bool> IsInMaintenanceAsync(QueueManager queue, IMaintenanceMode? explicitMode, CancellationToken cancellationToken) =>
        (explicitMode ?? queue.Runtime.Services?.GetService(typeof(IMaintenanceMode)) as IMaintenanceMode) is { } mode
            ? mode.IsActiveAsync(cancellationToken)
            : ValueTask.FromResult(false);

    public static DateTimeOffset FloorSecond(DateTimeOffset time) =>
        new(time.Year, time.Month, time.Day, time.Hour, time.Minute, time.Second, TimeSpan.Zero);

    public static DateTimeOffset NextSubMinuteTick(ScheduledJob[] subMinuteJobs, DateTimeOffset currentTick, DateTimeOffset minuteEnd)
    {
        var earliest = minuteEnd;
        foreach (var job in subMinuteJobs)
        {
            var interval = job.RepeatSeconds!.Value;
            var nextSecond = ((currentTick.Second / interval) + 1) * interval;
            if (nextSecond >= 60)
                continue;
            var candidate = new DateTimeOffset(currentTick.Year, currentTick.Month, currentTick.Day, currentTick.Hour, currentTick.Minute, nextSecond, TimeSpan.Zero);
            if (candidate < earliest)
                earliest = candidate;
        }
        return earliest;
    }

    public static async Task<bool> WaitUntilAsync(DateTimeOffset next, TimeProvider time, CancellationToken cancellationToken)
    {
        while (true)
        {
            var remaining = next - time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
                return true;
            try
            {
                await Task.Delay(remaining, time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }
    }

    private static async Task NotifyAsync(
        QueueManager queue,
        ScheduledJob job,
        DateTimeOffset tick,
        Func<IScheduleObserver, CancellationToken, Task> invoke,
        CancellationToken cancellationToken)
    {
        if (queue.Runtime.Services?.GetService(typeof(IEnumerable<IScheduleObserver>)) is not IEnumerable<IScheduleObserver> observers)
            return;
        foreach (var observer in observers)
        {
            try
            {
                await invoke(observer, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                JobsLog.ScheduleFailed(queue.Runtime.Logger, job.Name, tick, error);
            }
        }
    }
}

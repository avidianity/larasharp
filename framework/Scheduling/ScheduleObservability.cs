using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Scheduling.Events;

namespace Larasharp.Framework.Scheduling;

internal static class ScheduleObservability
{
    internal const string InterruptKey = "schedule:interrupt";

    public static async Task<long?> ReadInterruptAsync(QueueManager queue, CancellationToken cancellationToken) =>
        (await TryReadInterruptAsync(queue, cancellationToken).ConfigureAwait(false)).Value;

    public static async Task<InterruptBaseline> ReadInterruptBaselineAsync(
        QueueManager queue, DateTimeOffset started, CancellationToken cancellationToken)
    {
        var startedMs = started.ToUnixTimeMilliseconds();
        var (ok, value) = await TryReadInterruptAsync(queue, cancellationToken).ConfigureAwait(false);
        return new InterruptBaseline(ok, value, startedMs);
    }

    public static async Task<bool> IsInterruptedAsync(QueueManager queue, InterruptBaseline baseline, CancellationToken cancellationToken)
    {
        var (ok, current) = await TryReadInterruptAsync(queue, cancellationToken).ConfigureAwait(false);
        return ok && baseline.Observe(current);
    }

    private static async Task<(bool Ok, long? Value)> TryReadInterruptAsync(QueueManager queue, CancellationToken cancellationToken)
    {
        try
        {
            return (true, await queue.ScheduledJobs.Atomics.GetAsync(queue.ScheduledJobs.ForInstance(InterruptKey), cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await ScheduleFailure.ReportAsync(queue, error).ConfigureAwait(false);
            ScheduleLog.ScheduleFailed(queue.ScheduledJobs.Logger, InterruptKey, queue.ScheduledJobs.Time.GetUtcNow(), error);
            return (false, null);
        }
    }

    internal sealed class InterruptBaseline(bool initialized, long? value, long startedMs)
    {
        public bool Observe(long? current)
        {
            if (!initialized)
            {
                initialized = true;
                value = current;
                return current >= startedMs;
            }
            return current is not null && current != value;
        }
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
        if (queue.Jobs.Services?.GetService(typeof(IEnumerable<IScheduleObserver>)) is not IEnumerable<IScheduleObserver> observers)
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
                await ScheduleFailure.ReportAsync(queue, error).ConfigureAwait(false);
                ScheduleLog.ScheduleFailed(queue.ScheduledJobs.Logger, job.Name, tick, error);
            }
        }
    }
}

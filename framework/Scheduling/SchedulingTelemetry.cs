using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Scheduling;

internal static class SchedulingTelemetry
{
    internal const string SourceName = "Larasharp.Scheduling";

    private static readonly ActivitySource TraceSource = new(SourceName);
    private static readonly Meter Metrics = new(SourceName);
    private static readonly Histogram<double> Duration = Metrics.CreateHistogram<double>("scheduling.task.duration", "ms");
    private static readonly Counter<long> ExecutedTasks = Metrics.CreateCounter<long>("scheduling.tasks.executed");
    private static readonly Counter<long> FailedTasks = Metrics.CreateCounter<long>("scheduling.tasks.failed");
    private static readonly Counter<long> SkippedTasks = Metrics.CreateCounter<long>("scheduling.tasks.skipped");

    public static Activity? StartTask(string taskName, string expression, DateTimeOffset tick)
    {
        var previous = Activity.Current;
        Activity.Current = null;
        var activity = TraceSource.StartActivity($"schedule.task {taskName}", ActivityKind.Internal);
        if (activity is null)
        {
            Activity.Current = previous;
            return null;
        }
        activity.SetTag("scheduling.task", taskName);
        activity.SetTag("scheduling.expression", expression);
        activity.SetTag("scheduling.tick", tick.ToString("O"));
        return activity;
    }

    public static void Executed(string taskName, TimeSpan duration)
    {
        var tags = new TagList { { "scheduling.task", taskName } };
        ExecutedTasks.Add(1, tags);
        Duration.Record(duration.TotalMilliseconds, tags);
    }

    public static void Skipped(Activity? activity, string taskName, string reason)
    {
        activity?.SetTag("scheduling.skipped", true);
        activity?.SetTag("scheduling.skip_reason", reason);
        SkippedTasks.Add(1, new TagList { { "scheduling.task", taskName }, { "scheduling.skip_reason", reason } });
    }

    public static void Failed(Activity? activity, string taskName, TimeSpan duration, Exception error)
    {
        var tags = new TagList { { "scheduling.task", taskName } };
        FailedTasks.Add(1, tags);
        Duration.Record(duration.TotalMilliseconds, tags);
        activity?.SetStatus(ActivityStatusCode.Error, error.Message);
        activity?.SetTag("error.type", error.GetType().FullName);
    }
}

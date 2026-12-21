using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Queue;

internal static class QueueMetrics
{
    internal const string MeterName = "Larasharp.Queue";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> QueuedCounter = Meter.CreateCounter<long>(
        "queue.jobs.queued", "{job}", "Number of jobs queued onto a connection.");
    private static readonly Counter<long> ProcessedCounter = Meter.CreateCounter<long>(
        "queue.jobs.processed", "{job}", "Number of jobs processed successfully.");
    private static readonly Counter<long> FailedCounter = Meter.CreateCounter<long>(
        "queue.jobs.failed", "{job}", "Number of jobs that failed permanently.");
    private static readonly Counter<long> ReleasedCounter = Meter.CreateCounter<long>(
        "queue.jobs.released", "{job}", "Number of job attempts released for retry.");
    private static readonly Histogram<double> DurationHistogram = Meter.CreateHistogram<double>(
        "queue.job.duration", "ms", "Elapsed duration of job attempts in milliseconds.");

    public static void Queued(string connection, string queue, string job) =>
        QueuedCounter.Add(1, Tags(connection, queue, job));

    public static void Processed(string connection, string queue, string job, TimeSpan duration)
    {
        var tags = Tags(connection, queue, job);
        ProcessedCounter.Add(1, tags);
        DurationHistogram.Record(duration.TotalMilliseconds, tags);
    }

    public static void Failed(string connection, string queue, string job, TimeSpan duration)
    {
        var tags = Tags(connection, queue, job);
        FailedCounter.Add(1, tags);
        if (duration > TimeSpan.Zero)
            DurationHistogram.Record(duration.TotalMilliseconds, tags);
    }

    public static void Released(string connection, string queue, string job, TimeSpan duration)
    {
        var tags = Tags(connection, queue, job);
        ReleasedCounter.Add(1, tags);
        DurationHistogram.Record(duration.TotalMilliseconds, tags);
    }

    private static TagList Tags(string connection, string queue, string job) => new()
    {
        { "queue.connection", connection },
        { "queue.name", queue },
        { "queue.job", job },
    };
}

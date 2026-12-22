using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Database;

internal static class DatabaseTelemetry
{
    internal const string SourceName = "Larasharp.Database";

    private static readonly ActivitySource Source = new(SourceName);
    private static readonly Meter Meter = new(SourceName);
    private static readonly Counter<long> QueriesCounter = Meter.CreateCounter<long>(
        "db.client.queries", "{query}", "Number of database commands executed.");
    private static readonly Histogram<double> DurationHistogram = Meter.CreateHistogram<double>(
        "db.client.operation.duration", "ms", "Duration of database operations in milliseconds.");

    public static Activity? StartCommand(string operation, int parameterCount, int statementCount = 1)
    {
        var activity = Source.StartActivity($"db.{operation}", ActivityKind.Client);
        if (activity is null)
            return null;
        activity.SetTag("db.operation.name", operation);
        activity.SetTag("db.parameter.count", parameterCount);
        if (statementCount > 1)
            activity.SetTag("db.batch.size", statementCount);
        return activity;
    }

    public static void FinishCommand(Activity? activity, string operation, TimeSpan elapsed, Exception? failure = null)
    {
        var status = failure is null ? "ok" : "error";
        var tags = new TagList
        {
            { "db.operation.name", operation },
            { "db.status", status },
        };
        QueriesCounter.Add(1, tags);
        DurationHistogram.Record(elapsed.TotalMilliseconds, tags);
        if (failure is null || activity is null)
            return;
        activity.SetStatus(ActivityStatusCode.Error, failure.Message);
        activity.SetTag("error.type", failure.GetType().FullName);
    }

    public static async Task<T> RunAsync<T>(string operation, int parameterCount, Func<Task<T>> execute, int statementCount = 1)
    {
        var started = Stopwatch.GetTimestamp();
        using var activity = StartCommand(operation, parameterCount, statementCount);
        try
        {
            var result = await execute().ConfigureAwait(false);
            FinishCommand(activity, operation, Stopwatch.GetElapsedTime(started));
            return result;
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            FinishCommand(activity, operation, Stopwatch.GetElapsedTime(started), failure);
            throw;
        }
    }
}

using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Hashing;

/// <summary>Zero-dependency OpenTelemetry-compatible tracing and metrics for password hashing.</summary>
public static class HashingTelemetry
{
    public const string SourceName = "Larasharp.Hashing";

    private static readonly ActivitySource TraceSource = new(SourceName);
    private static readonly Meter Metrics = new(SourceName);
    private static readonly Counter<long> Operations = Metrics.CreateCounter<long>("hashing.operations");
    private static readonly Histogram<double> Duration = Metrics.CreateHistogram<double>("hashing.duration", unit: "ms");

    internal static T Execute<T>(string operation, string driver, Func<T> action)
    {
        var start = Stopwatch.GetTimestamp();
        using var activity = StartActivity(operation, driver);
        try
        {
            return action();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, error.Message);
            activity?.SetTag("error.type", error.GetType().FullName);
            throw;
        }
        finally
        {
            RecordMetrics(operation, driver, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }

    private static Activity? StartActivity(string operation, string driver)
    {
        var activity = TraceSource.StartActivity($"hash.{operation}", ActivityKind.Internal);
        activity?.SetTag("hashing.operation", operation);
        activity?.SetTag("hashing.driver", driver);
        return activity;
    }

    private static void RecordMetrics(string operation, string driver, double durationMs)
    {
        var tags = new TagList
        {
            { "hashing.operation", operation },
            { "hashing.driver", driver },
        };
        Operations.Add(1, tags);
        Duration.Record(durationMs, tags);
    }
}

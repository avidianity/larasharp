using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Zero-dependency OpenTelemetry-compatible tracing and metrics for broadcasting.</summary>
public static class BroadcastingTelemetry
{
    public const string SourceName = "Larasharp.Broadcasting";

    private static readonly ActivitySource TraceSource = new(SourceName);
    private static readonly Meter Metrics = new(SourceName);
    private static readonly Counter<long> BroadcastEvents = Metrics.CreateCounter<long>("broadcast.events");
    private static readonly Counter<long> BroadcastErrors = Metrics.CreateCounter<long>("broadcast.errors");
    private static readonly Histogram<double> BroadcastDuration = Metrics.CreateHistogram<double>("broadcast.duration", unit: "ms");
    private static readonly UpDownCounter<long> ActiveConnections = Metrics.CreateUpDownCounter<long>("broadcast.connections");

    internal static Activity? StartBroadcast(string driver, string eventName, int channelCount)
    {
        var activity = TraceSource.StartActivity($"broadcast {eventName}", ActivityKind.Producer);
        activity?.SetTag("broadcast.driver", driver);
        activity?.SetTag("broadcast.event", eventName);
        activity?.SetTag("broadcast.channels.count", channelCount);
        return activity;
    }

    internal static void RecordSuccess(string driver, string eventName, double durationMs)
    {
        var tags = new TagList { { "broadcast.driver", driver }, { "broadcast.event", eventName } };
        BroadcastEvents.Add(1, tags);
        BroadcastDuration.Record(durationMs, tags);
    }

    internal static void RecordError(Activity? activity, string driver, string eventName, double durationMs, Exception error)
    {
        var tags = new TagList
        {
            { "broadcast.driver", driver },
            { "broadcast.event", eventName },
            { "error.type", error.GetType().Name },
        };
        BroadcastErrors.Add(1, tags);
        BroadcastDuration.Record(durationMs, tags);
        activity?.SetStatus(ActivityStatusCode.Error, error.Message);
        activity?.SetTag("error.type", error.GetType().FullName);
    }

    internal static void ConnectionOpened() => ActiveConnections.Add(1);

    internal static void ConnectionClosed() => ActiveConnections.Add(-1);
}

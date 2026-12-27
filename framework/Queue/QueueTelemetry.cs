using System.Diagnostics;

namespace Larasharp.Framework.Queue;

internal static class QueueTelemetry
{
    internal const string SourceName = "Larasharp.Queue";

    private static readonly ActivitySource Source = new(SourceName);

    public static Activity? StartPublish(string connection, JobPayload payload)
    {
        var name = $"queue.publish {payload.Queue}";
        Activity? activity = Activity.Current is null
            && !string.IsNullOrWhiteSpace(payload.TraceParent)
            && ActivityContext.TryParse(payload.TraceParent, payload.TraceState, isRemote: false, out var parent)
                ? Source.StartActivity(name, ActivityKind.Producer, parent)
                : Source.StartActivity(name, ActivityKind.Producer);
        TagMessaging(activity, "publish", connection, payload);
        return activity;
    }

    public static JobPayload WithTraceContext(JobPayload payload, Activity? producer)
    {
        var carrier = producer ?? Activity.Current;
        if (carrier is null || string.IsNullOrEmpty(carrier.Id))
            return payload;
        if (string.Equals(payload.TraceParent, carrier.Id, StringComparison.Ordinal)
            && string.Equals(payload.TraceState, carrier.TraceStateString, StringComparison.Ordinal))
            return payload;
        return payload with { TraceParent = carrier.Id, TraceState = carrier.TraceStateString };
    }

    public static Activity? StartProcess(string connection, JobPayload payload)
    {
        var name = $"queue.process {payload.Queue}";
        Activity? activity;
        if (!string.IsNullOrWhiteSpace(payload.TraceParent)
            && ActivityContext.TryParse(payload.TraceParent, payload.TraceState, isRemote: true, out var parent))
        {
            activity = Source.StartActivity(name, ActivityKind.Consumer, parent);
        }
        else
        {
            var previous = Activity.Current;
            Activity.Current = null;
            activity = Source.StartActivity(name, ActivityKind.Consumer);
            if (activity is null)
                Activity.Current = previous;
        }
        if (activity is not null)
        {
            TagMessaging(activity, "process", connection, payload);
            activity.SetTag("queue.attempt", payload.Attempts);
        }
        return activity;
    }

    public static void MarkError(Activity? activity, Exception exception)
    {
        if (activity is null)
            return;
        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity.SetTag("error.type", exception.GetType().FullName);
        activity.SetTag("exception.message", exception.Message);
    }

    private static void TagMessaging(Activity? activity, string operation, string connection, JobPayload payload)
    {
        if (activity is null)
            return;
        activity.SetTag("messaging.system", "larasharp.queue");
        activity.SetTag("messaging.operation.name", operation);
        activity.SetTag("messaging.destination.name", payload.Queue);
        activity.SetTag("messaging.message.id", payload.Id.ToString());
        activity.SetTag("queue.connection", connection);
        activity.SetTag("queue.job", payload.Job);
    }
}

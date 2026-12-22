using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Events;

internal static class EventTelemetry
{
    private static readonly Meter Metrics = new("Larasharp.Events");
    private static readonly ActivitySource TraceSource = new("Larasharp.Events");
    private static readonly Counter<long> DispatchedEvents = Metrics.CreateCounter<long>("events.dispatched");
    private static readonly Counter<long> FailedListeners = Metrics.CreateCounter<long>("events.listener.failed");

    public static Activity? StartDispatch(string eventName, int discoveredListeners)
    {
        DispatchedEvents.Add(1, new TagList { { "event.name", eventName } });
        var activity = TraceSource.StartActivity($"event.dispatch {eventName}", ActivityKind.Internal);
        activity?.SetTag("event.name", eventName);
        activity?.SetTag("event.listeners.count", discoveredListeners);
        return activity;
    }

    public static void ListenerFailed(Activity? activity, string eventName, Exception error)
    {
        FailedListeners.Add(1, new TagList { { "event.name", eventName } });
        activity?.SetStatus(ActivityStatusCode.Error, error.Message);
        activity?.SetTag("error.type", error.GetType().FullName);
    }
}

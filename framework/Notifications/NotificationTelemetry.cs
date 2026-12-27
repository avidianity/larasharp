using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Notifications;

internal static class NotificationTelemetry
{
    internal const string SourceName = "Larasharp.Notifications";

    private static readonly ActivitySource TraceSource = new(SourceName);
    private static readonly Meter Metrics = new(SourceName);
    private static readonly Counter<long> Sent = Metrics.CreateCounter<long>("notifications.sent", "{notification}", "Delivered notifications.");
    private static readonly Counter<long> Failed = Metrics.CreateCounter<long>("notifications.failed", "{notification}", "Failed notifications.");

    public static async Task DispatchAsync(string notificationType, string channel, Func<Task<bool>> deliver)
    {
        using var activity = TraceSource.StartActivity($"notification.send {channel}", ActivityKind.Internal);
        activity?.SetTag("notification.type", notificationType);
        activity?.SetTag("notification.channel", channel);
        var tags = new TagList { { "notification.type", notificationType }, { "notification.channel", channel } };
        try
        {
            if (await deliver().ConfigureAwait(false))
                Sent.Add(1, tags);
            else
                activity?.SetTag("notification.skipped", true);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Failed.Add(1, tags);
            activity?.SetStatus(ActivityStatusCode.Error, error.GetType().Name);
            activity?.SetTag("error.type", error.GetType().FullName);
            throw;
        }
    }
}

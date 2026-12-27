using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Mail;

internal static class MailTelemetry
{
    internal const string SourceName = "Larasharp.Mail";

    private static readonly ActivitySource TraceSource = new(SourceName);
    private static readonly Meter Metrics = new(SourceName);
    private static readonly Counter<long> Sent = Metrics.CreateCounter<long>("mail.sent", "{message}");
    private static readonly Counter<long> Failed = Metrics.CreateCounter<long>("mail.failed", "{message}");
    private static readonly Histogram<double> Duration = Metrics.CreateHistogram<double>("mail.duration", "ms");

    public static async Task<bool> DeliverAsync(string transport, Email email, Func<Task<bool>> send)
    {
        var started = Stopwatch.GetTimestamp();
        using var activity = TraceSource.StartActivity("mail.send", ActivityKind.Client);
        if (activity is not null)
        {
            activity.SetTag("mail.transport", transport);
            activity.SetTag("mail.recipient.count", email.AllTo.Count + email.Cc.Count + email.Bcc.Count);
            activity.SetTag("mail.attachment.count", email.Attachments.Count);
        }
        var tags = new TagList { { "mail.transport", transport } };
        try
        {
            var delivered = await send().ConfigureAwait(false);
            if (delivered)
            {
                Sent.Add(1, tags);
                Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, tags);
            }
            else
            {
                activity?.SetTag("mail.cancelled", true);
            }
            return delivered;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Failed.Add(1, tags);
            Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, tags);
            activity?.SetStatus(ActivityStatusCode.Error, error.GetType().Name);
            activity?.SetTag("error.type", error.GetType().FullName);
            throw;
        }
    }
}

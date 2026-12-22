using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Mail;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Xunit;

namespace Larasharp.Tests.Unit.Mail;

public sealed class DeliveryTelemetryStatusTests
{
    private const string LeakedAddress = "private.person@example.test";

    [Fact]
    public async Task MailSpanStatusUsesTheExceptionTypeAndNeverTheMessage()
    {
        using var probe = new SpanProbe("Larasharp.Mail");
        var email = new Email(LeakedAddress, "Subject", "Body");

        await Assert.ThrowsAsync<SmtpException>(() => MailTelemetry.DeliverAsync("smtp", email,
            () => throw new SmtpException($"5.1.1 <{LeakedAddress}>: Recipient address rejected")));

        var span = Assert.Single(probe.Spans, activity => activity.OperationName == "mail.send" && activity.Status == ActivityStatusCode.Error);
        Assert.Equal(nameof(SmtpException), span.StatusDescription);
        probe.AssertNoLeak(LeakedAddress);
    }

    [Fact]
    public async Task NotificationSpanStatusUsesTheExceptionTypeAndNeverTheMessage()
    {
        using var probe = new SpanProbe("Larasharp.Notifications");

        await Assert.ThrowsAsync<InvalidOperationException>(() => NotificationTelemetry.DispatchAsync("Probe", "mail",
            () => throw new InvalidOperationException($"Mailbox unavailable for {LeakedAddress}.")));

        var span = Assert.Single(probe.Spans, activity => activity.OperationName == "notification.send mail" && activity.Status == ActivityStatusCode.Error);
        Assert.Equal(nameof(InvalidOperationException), span.StatusDescription);
        probe.AssertNoLeak(LeakedAddress);
    }

    private sealed class SpanProbe : IDisposable
    {
        private readonly ActivityListener listener;

        internal SpanProbe(string sourceName)
        {
            listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == sourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Spans.Enqueue,
            };
            ActivitySource.AddActivityListener(listener);
        }

        internal ConcurrentQueue<Activity> Spans { get; } = new();

        internal void AssertNoLeak(string forbidden)
        {
            foreach (var span in Spans)
            {
                Assert.DoesNotContain(forbidden, span.StatusDescription ?? "", StringComparison.Ordinal);
                foreach (var tag in span.TagObjects)
                    Assert.DoesNotContain(forbidden, tag.Value?.ToString() ?? "", StringComparison.Ordinal);
            }
        }

        public void Dispose() => listener.Dispose();
    }
}

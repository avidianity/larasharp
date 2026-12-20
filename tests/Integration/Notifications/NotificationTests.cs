using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Notifications;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Integration.Notifications;

public sealed class NotificationTests
{
    private static readonly DateTimeOffset Due = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task QueuesOneJobPerChosenChannel() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var fake = new QueueFake(JobDiscovery.Discover(typeof(Harness).Assembly));
        var notify = new Notifier(harness.Manager(fake), new DispatchOptions());
        await notify.SendAsync(new Recipient("a") { Email = "a@example.test" }, new InvoiceReady { DueAt = Due }, Token).ConfigureAwait(true);
        await notify.SendAsync(new Recipient("b") { Email = "b@example.test", Phone = "+15550100" }, new InvoiceReady { DueAt = Due }, Token)
            .ConfigureAwait(true);
        Assert.Equal(["mail", "mail", "text"], fake.Pushed<SendNotificationJob>().Select(job => job.Channel));
        fake.AssertPushed<SendNotificationJob>(job => job.Recipient.Id == "b" && job.Channel == Notification.Text);
        Assert.Throws<InvalidOperationException>(fake.AssertNothingPushed);
    });

    [Fact]
    public Task RendersInTheRecipientTimeZoneAndCapturesInTheArrayDriver() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var transport = (ArrayTransport)NotificationTransports.Create("array", new CapturingLogger());
        harness.Register(typeof(INotificationTransport), transport);
        var notify = new Notifier(harness.Manager(), new DispatchOptions { Connection = "sync" });
        var recipient = new Recipient("r") { Email = "r@example.test", Phone = "+15550101", TimeZone = "Asia/Jerusalem" };
        await notify.SendAsync(recipient, new InvoiceReady { DueAt = Due }, Token).ConfigureAwait(true);
        Assert.Equal(
            [
                new Delivery(typeof(InvoiceReady).FullName!, "mail", recipient, "r@example.test", "Invoice ready", "Due 2026-12-20 12:00"),
                new Delivery(typeof(InvoiceReady).FullName!, "text", recipient, "+15550101", "", "Invoice due 2026-12-20 12:00"),
            ],
            transport.SentTo<InvoiceReady>(recipient));
    });

    [Fact]
    public Task WritesToTheLogByDefaultAndRefusesRealDelivery() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var logger = new CapturingLogger();
        harness.Register(typeof(INotificationTransport), NotificationTransports.Create("log", logger));
        var notify = new Notifier(harness.Manager(), new DispatchOptions { Connection = "sync" });
        await notify.SendAsync(new Recipient("l") { Email = "l@example.test" }, new InvoiceReady { DueAt = Due }, Token).ConfigureAwait(true);
        var line = Assert.Single(logger.Lines);
        Assert.Contains("l@example.test: Invoice ready", line, StringComparison.Ordinal);
        Assert.Contains("Due 2026-12-20 10:00", line, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => NotificationTransports.Create("legacy", logger));
    });
}

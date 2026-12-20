using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Failures;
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
    public Task FindsDeliveriesByStableRecipientId() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var fake = new NotificationFake();
        harness.Register(typeof(INotificationTransport), fake);
        var notify = new Notifier(harness.Manager(), new DispatchOptions { Connection = "sync" });
        var recipient = new Recipient("buyer") { Email = "original@example.test" };
        await notify.SendAsync(recipient, new InvoiceReady { DueAt = Due }, Token).ConfigureAwait(true);

        var updated = recipient with { Email = "updated@example.test", TimeZone = "Asia/Manila" };
        var delivery = Assert.Single(fake.SentTo<InvoiceReady>(updated));
        Assert.Equal(recipient.Email, delivery.Route);
        Assert.Empty(fake.SentTo<InvoiceReady>(recipient with { Id = "other" }));
    });

    [Fact]
    public Task RevokesMailAfterDispatchAndKeepsText() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var recipient = new Recipient("buyer") { Email = "buyer@example.test", Phone = "+15550100" };
        var fake = new NotificationFake();
        var eligibility = new Preferences();
        harness.Register(typeof(INotificationTransport), fake);
        harness.Register(typeof(INotificationEligibility), eligibility);
        var queued = new QueueFake(JobDiscovery.Discover(typeof(Harness).Assembly));
        var queue = harness.Manager(queued);
        await new Notifier(queue, new DispatchOptions()).SendAsync(recipient, new InvoiceReady { DueAt = Due }, Token).ConfigureAwait(true);
        queued.AssertNotificationQueued<InvoiceReady>(recipient, Notification.Mail);
        queued.AssertNotificationQueued<InvoiceReady>(recipient, Notification.Text);
        Assert.Throws<InvalidOperationException>(() => queued.AssertNotificationQueued<InvoiceReady>(recipient, "missing"));
        fake.AssertNothingSent();

        eligibility.MailEnabled = false;
        foreach (var payload in queued.Payloads)
            await queue.Runner.RunSyncAsync(payload, queue.Connection("sync"), Token).ConfigureAwait(true);
        Assert.Equal(Notification.Text, Assert.Single(fake.SentTo<InvoiceReady>(recipient)).Channel);
    });

    private sealed class Preferences : INotificationEligibility
    {
        public bool MailEnabled { get; set; } = true;

        public Task<bool> ShouldSendAsync(Recipient recipient, Notification notification, string channel, CancellationToken cancellationToken) =>
            Task.FromResult(channel != Notification.Mail || MailEnabled);
    }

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
        fake.AssertNotificationQueued<InvoiceReady>(new Recipient("b"), Notification.Text);
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotificationQueued<InvoiceReady>(new Recipient("a"), Notification.Text));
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
        Assert.Contains(typeof(InvoiceReady).FullName!, line, StringComparison.Ordinal);
        Assert.Contains("via mail", line, StringComparison.Ordinal);
        Assert.DoesNotContain("l@example.test", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Invoice ready", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Due 2026-12-20 10:00", line, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => NotificationTransports.Create("legacy", logger));
    });

    [Fact]
    public Task RoutesEachChannelWithItsOwnConnectionQueueDelayAndDefaults() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var registry = JobDiscovery.Discover(typeof(Harness).Assembly);
        var mailDriver = new QueueFake(registry);
        var smsDriver = new QueueFake(registry);
        var queue = new QueueManager(new QueueSetup
        {
            Connections =
            [
                new QueueConnection("mail-conn", mailDriver),
                new QueueConnection("sms-conn", smsDriver),
            ],
            Default = "mail-conn",
            Registry = registry,
            Time = harness.Time,
            Atomics = harness.CreateAtomics(),
            Failed = new NullFailedJobStore(),
        });
        var notifier = new Notifier(queue, new DispatchOptions { Connection = "mail-conn", Queue = "fallback" });
        var recipient = new Recipient("buyer") { Email = "buyer@example.test", Phone = "+15550100" };
        var alert = new RoutedAlert
        {
            MailQueue = "emails",
            MailDelay = TimeSpan.FromMinutes(2),
            TextConnection = "sms-conn",
            TextQueue = "texts",
            TextDelay = TimeSpan.FromSeconds(30),
        };

        await notifier.SendAsync(recipient, alert, Token).ConfigureAwait(true);

        var mailPayload = Assert.Single(mailDriver.Payloads);
        Assert.Equal("emails", mailPayload.Queue);
        Assert.Equal(harness.Time.GetUtcNow() + TimeSpan.FromMinutes(2), mailDriver.AvailableAt(mailPayload.Id));
        var smsPayload = Assert.Single(smsDriver.Payloads);
        Assert.Equal("texts", smsPayload.Queue);
        Assert.Equal(harness.Time.GetUtcNow() + TimeSpan.FromSeconds(30), smsDriver.AvailableAt(smsPayload.Id));

        await notifier.SendAsync(recipient, new RoutedAlert { ReturnNullForText = true },
            new DispatchOptions { Connection = "sms-conn", Queue = "custom" }, Token).ConfigureAwait(true);
        Assert.Equal(3, smsDriver.Payloads.Count);
        Assert.Equal("custom", smsDriver.Payloads[^1].Queue);

        var invalid = new RoutedAlert { MailQueue = "emails", TextConnection = "missing" };
        await Assert.ThrowsAsync<ArgumentException>(() => notifier.SendAsync(recipient, invalid, Token)).ConfigureAwait(true);
        Assert.Single(mailDriver.Payloads);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task HonorsPerChannelAfterCommitWithinDatabaseTransactions() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var notifier = new Notifier(queue, new DispatchOptions());
        var recipient = new Recipient("buyer") { Email = "buyer@example.test", Phone = "+15550100" };
        var alert = new RoutedAlert
        {
            MailQueue = "emails",
            MailAfterCommit = false,
            TextQueue = "texts",
            TextAfterCommit = true,
        };

        await DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            await notifier.SendAsync(recipient, alert, Token).ConfigureAwait(true);
            Assert.Equal(1, await queue.SizeAsync("emails", null, Token).ConfigureAwait(true));
            Assert.Equal(0, await queue.SizeAsync("texts", null, Token).ConfigureAwait(true));
        }, Token).ConfigureAwait(true);

        Assert.Equal(1, await queue.SizeAsync("emails", null, Token).ConfigureAwait(true));
        Assert.Equal(1, await queue.SizeAsync("texts", null, Token).ConfigureAwait(true));
    });
}

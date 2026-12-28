using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Notifications;
using Larasharp.Tests.Support.Queue;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications;

public sealed class NotificationOverhaulTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task ValidatesRecipientTimeZoneAndViaBeforeQueueingAndDeduplicatesChannels() =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            var fakeQueue = new QueueFake(JobDiscovery.Discover(typeof(NotificationOverhaulTests).Assembly));
            var notifier = new Notifier(harness.Manager(fakeQueue), new DispatchOptions());
            var valid = new Recipient("u1") { Email = "u1@example.test", Phone = "+15550100" };

            await Assert.ThrowsAsync<ArgumentException>(() =>
                notifier.SendAsync(new Recipient("   ") { Email = "u1@example.test" }, new RichNotice(), Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<TimeZoneNotFoundException>(() =>
                notifier.SendAsync(valid with { TimeZone = "Mars/Olympus" }, new RichNotice(), Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                notifier.SendAsync(valid, new NullViaNotice(), Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                notifier.SendAsync(valid, new BlankChannelNotice(), Token)).ConfigureAwait(true);
            // Batch fails atomically before enqueueing earlier valid recipients.
            await Assert.ThrowsAsync<TimeZoneNotFoundException>(() =>
                notifier.SendAsync([valid, valid with { Id = "u2", TimeZone = "Invalid/Zone" }], new RichNotice(), Token)).ConfigureAwait(true);
            fakeQueue.AssertNothingPushed();

            // Duplicate channels in Via deduplicate to one job per unique channel.
            await notifier.SendAsync(valid, new DuplicateChannelNotice(), Token).ConfigureAwait(true);
            Assert.Equal([Notification.Mail, Notification.Database], fakeQueue.Pushed<SendNotificationJob>().Select(job => job.Channel));
        });

    [Fact]
    public Task SendNowAsyncDeliversInlineForSingleAndBatchHonoringEligibilityAndEvents() =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            var fakeQueue = new QueueFake(JobDiscovery.Discover(typeof(NotificationOverhaulTests).Assembly));
            var mailTransport = new ArrayMailTransport();
            var store = new MemoryNotificationStore();
            var clock = new Clock();
            clock.Freeze(Now);
            var transport = new ArrayTransport(mailTransport, store, clock);
            var events = new RecordingEvents();
            harness.Register(typeof(INotificationTransport), transport);
            harness.Register(typeof(IEventDispatcher), events);
            harness.Register(typeof(INotificationEligibility), new SkipTextEligibility());

            var notifier = new Notifier(harness.Manager(fakeQueue), new DispatchOptions());
            var first = new Recipient("u1") { Email = "u1@example.test", Phone = "+15550101", TimeZone = "Asia/Jerusalem" };
            var second = new Recipient("u2") { Email = "u2@example.test", Phone = "+15550102" };

            await notifier.SendNowAsync([first, second], new RichNotice(), Token).ConfigureAwait(true);
            fakeQueue.AssertNothingPushed();

            // Text skipped by eligibility; mail + database delivered for both recipients.
            Assert.Equal(4, transport.Sent.Count);
            Assert.Equal(2, mailTransport.Sent.Count);
            var firstMail = mailTransport.Sent[0];
            Assert.Equal("u1@example.test", firstMail.To);
            Assert.Equal("<p>Hello u1</p>", firstMail.HtmlBody);
            Assert.Equal("alerts@example.test", firstMail.From);
            Assert.Equal("reply@example.test", firstMail.ReplyTo);
            Assert.Equal(["cc@example.test"], firstMail.Cc);
            Assert.Equal(["bcc@example.test"], firstMail.Bcc);
            Assert.Single(firstMail.Attachments);
            Assert.Equal("1", firstMail.Headers["X-Notice"]);

            // Database notifications persisted with clock timestamp and support read tracking.
            var stored = await store.ListAsync(Recipient.DefaultType, "u1", unreadOnly: true, Token).ConfigureAwait(true);
            var record = Assert.Single(stored);
            Assert.Equal("notice.rich", record.Type);
            Assert.Equal("""{"id":"u1"}""", record.Data);
            Assert.Equal(Now, record.CreatedAt);
            Assert.Null(record.ReadAt);
            Assert.True(await store.MarkAsReadAsync(record.Id, Recipient.DefaultType, "u1", Now.AddMinutes(5), Token).ConfigureAwait(true));
            Assert.False(await store.MarkAsReadAsync(record.Id, Recipient.DefaultType, "u1", Now.AddMinutes(6), Token).ConfigureAwait(true));
            Assert.False(await store.MarkAsReadAsync(record.Id, Recipient.DefaultType, "u2", Now.AddMinutes(6), Token).ConfigureAwait(true));
            Assert.Empty(await store.ListAsync(Recipient.DefaultType, "u1", unreadOnly: true, Token).ConfigureAwait(true));
            Assert.Single(await store.ListAsync(Recipient.DefaultType, "u1", unreadOnly: false, Token).ConfigureAwait(true));
            Assert.Equal(1, await store.MarkAllAsReadAsync(Recipient.DefaultType, "u2", Now.AddMinutes(7), Token).ConfigureAwait(true));
            Assert.Equal(0, await store.MarkAllAsReadAsync(Recipient.DefaultType, "u2", Now.AddMinutes(8), Token).ConfigureAwait(true));

            // Single-recipient SendNowAsync + NotificationSending cancellation.
            events.CancelSending = true;
            await notifier.SendNowAsync(first, new RichNotice(), Token).ConfigureAwait(true);
            Assert.Equal(4, transport.Sent.Count);
        });

    [Fact]
    public async Task LogTransportPersistsDatabaseChannelWhenStoreConfiguredAndRejectsUnsupportedForm()
    {
        var clock = new Clock();
        clock.Freeze(Now);
        var store = new MemoryNotificationStore();
        var transport = new LogTransport(NullLogger.Instance, null, store, clock);
        var recipient = new Recipient("u1");
        var delivery = NotificationChannel.Database.Render(new DefaultTypeDatabaseNotice(), recipient, new NotificationFormat(TimeZoneInfo.Utc));
        Assert.Equal(typeof(DefaultTypeDatabaseNotice).FullName, delivery.Subject);

        await transport.SendAsync(delivery, Token);
        var saved = Assert.Single(await store.ListAsync(Recipient.DefaultType, "u1", unreadOnly: true, Token));
        Assert.Equal(typeof(DefaultTypeDatabaseNotice).FullName, saved.Type);
        Assert.Equal("{}", saved.Data);

        Assert.Throws<NotSupportedException>(() =>
            NotificationChannel.Database.Render(new InvoiceReady { DueAt = Now }, recipient, new NotificationFormat(TimeZoneInfo.Utc)));
    }

    [Fact]
    public async Task DiRegistersINotifierAndNotificationFakeRegisterInterceptsWithRichAssertions()
    {
        var services = Larasharp.Tests.Unit.JobProviderTests.Services();
        var fake = NotificationFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
        var first = new Recipient("u1") { Email = "u1@example.test", Phone = "+15550101" };
        var second = new Recipient("u2") { Email = "u2@example.test" };

        await notifier.SendAsync([first, second], new InvoiceReady { DueAt = Now }, Token);

        Assert.Equal(3, fake.Sent.Count);
        fake.AssertSentTo<InvoiceReady>(first, delivery => delivery.Channel == Notification.Mail);
        fake.AssertSentTimes<InvoiceReady>(first, 2);
        fake.AssertSentTimes<InvoiceReady>(first, 1, delivery => delivery.Channel == Notification.Text);
        fake.AssertNotSentTo<InvoiceReady>(second, delivery => delivery.Channel == Notification.Text);
        fake.AssertNotSentTo<RichNotice>(first);
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotSentTo<InvoiceReady>(second));
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentTimes<InvoiceReady>(second, 2));
        Assert.Same(fake, root.GetRequiredKeyedService<INotificationTransport>("array"));
        Assert.Same(fake, root.GetRequiredKeyedService<INotificationTransport>("log"));
    }

    private sealed class RichNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail, Text, Database];

        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) =>
            new("Rich Subject", $"Plain {recipient.Id}")
            {
                HtmlBody = $"<p>Hello {recipient.Id}</p>",
                From = "alerts@example.test",
                ReplyTo = "reply@example.test",
                Cc = ["cc@example.test"],
                Bcc = ["bcc@example.test"],
                Attachments = [EmailAttachment.FromText("info.txt", "data")],
                Headers = new Dictionary<string, string> { ["X-Notice"] = "1" },
            };

        public override TextMessage ToText(Recipient recipient, NotificationFormat format) => new("Text");

        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) =>
            new($$"""{"id":"{{recipient.Id}}"}""", "notice.rich");
    }

    private sealed class DefaultTypeDatabaseNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Database];
        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) => new("{}");
    }

    private sealed class DuplicateChannelNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail, Mail, Database, Database];
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("S", "B");
        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) => new("{}");
    }

    private sealed class NullViaNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => null!;
    }

    private sealed class BlankChannelNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => ["   "];
    }

    private sealed class SkipTextEligibility : INotificationEligibility
    {
        public Task<bool> ShouldSendAsync(Recipient recipient, Notification notification, string channel, CancellationToken cancellationToken) =>
            Task.FromResult(channel != Notification.Text);
    }

    private sealed class RecordingEvents : IEventDispatcher
    {
        public bool CancelSending { get; set; }

        public Task DispatchAsync(object value, CancellationToken cancellationToken)
        {
            if (CancelSending && value is NotificationSending sending)
                sending.Cancel();
            return Task.CompletedTask;
        }

        public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) => work();

        public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) => work();
    }
}

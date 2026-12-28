using Larasharp.Framework.Foundation;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications;

public sealed class NotificationFeaturesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MailMessagePreservesFromNameTagsAndMetadataAndStoreSupportsUnreadAndDelete()
    {
        var mailTransport = new ArrayMailTransport();
        var store = new MemoryNotificationStore();
        var clock = new Clock();
        clock.Freeze(Now);
        var transport = new ArrayTransport(mailTransport, store, clock);
        var queue = BuildQueue(clock, new FakeQueueDriver(), new ServiceCollection()
            .AddSingleton<INotificationTransport>(transport)
            .BuildServiceProvider());
        var notifier = new Notifier(queue, new DispatchOptions());
        var recipient = new Recipient("u1") { Email = "u1@example.test" };

        await notifier.SendNowAsync(recipient, new RichMetaNotice(IncludeFromName: true, IncludeTags: true, IncludeMetadata: true), Token).ConfigureAwait(true);
        var sentMail = Assert.Single(mailTransport.Sent);
        Assert.Equal("Billing Bot", sentMail.FromName);
        Assert.Equal(["billing", "priority"], sentMail.Tags);
        Assert.Equal("inv-77", sentMail.Metadata["invoice_id"]);

        // Each new field independently triggers extended Email rendering.
        mailTransport.Clear();
        await notifier.SendNowAsync(recipient, new RichMetaNotice(IncludeFromName: true, IncludeTags: false, IncludeMetadata: false), Token).ConfigureAwait(true);
        Assert.Equal("Billing Bot", Assert.Single(mailTransport.Sent).FromName);

        mailTransport.Clear();
        await notifier.SendNowAsync(recipient, new RichMetaNotice(IncludeFromName: false, IncludeTags: true, IncludeMetadata: false), Token).ConfigureAwait(true);
        Assert.Equal(["billing", "priority"], Assert.Single(mailTransport.Sent).Tags);

        mailTransport.Clear();
        await notifier.SendNowAsync(recipient, new RichMetaNotice(IncludeFromName: false, IncludeTags: false, IncludeMetadata: true), Token).ConfigureAwait(true);
        Assert.Equal("inv-77", Assert.Single(mailTransport.Sent).Metadata["invoice_id"]);

        // MemoryNotificationStore MarkAsUnreadAsync and DeleteAsync.
        var saved = (await store.ListAsync(Recipient.DefaultType, "u1", unreadOnly: true, Token).ConfigureAwait(true))[0];
        Assert.False(await store.MarkAsUnreadAsync(saved.Id, Recipient.DefaultType, "u1", Token).ConfigureAwait(true));
        Assert.True(await store.MarkAsReadAsync(saved.Id, Recipient.DefaultType, "u1", Now.AddMinutes(1), Token).ConfigureAwait(true));
        Assert.True(await store.MarkAsUnreadAsync(saved.Id, Recipient.DefaultType, "u1", Token).ConfigureAwait(true));
        Assert.False(await store.MarkAsUnreadAsync(saved.Id, Recipient.DefaultType, "other", Token).ConfigureAwait(true));
        Assert.False(await store.DeleteAsync(saved.Id, Recipient.DefaultType, "other", Token).ConfigureAwait(true));
        Assert.True(await store.DeleteAsync(saved.Id, Recipient.DefaultType, "u1", Token).ConfigureAwait(true));
        Assert.False(await store.DeleteAsync(saved.Id, Recipient.DefaultType, "u1", Token).ConfigureAwait(true));
    }

    [Fact]
    public async Task NotificationRoutingMiddlewareMaxExceptionsFailOnTimeoutAndShouldSendWork()
    {
        var clock = new Clock();
        clock.Freeze(Now);
        var journal = new Journal();
        var primary = new FakeQueueDriver { RequeueOnRelease = true };
        var fast = new FakeQueueDriver { RequeueOnRelease = true };
        var transport = new ArrayTransport();
        await using var provider = new ServiceCollection()
            .AddSingleton<INotificationTransport>(transport)
            .AddSingleton(journal)
            .BuildServiceProvider();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", primary), new QueueConnection("fast", fast)],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(NotificationFeaturesTests).Assembly),
            Atomics = new MemoryAtomicStore(clock),
            Failed = new NullFailedJobStore(),
            Time = clock,
            Services = provider,
        });
        var notifier = new Notifier(queue, new DispatchOptions());
        var recipient = new Recipient("u1") { Email = "u1@example.test", Phone = "+15550100" };

        // Negative ViaDelays rejected cleanly.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            notifier.SendAsync(recipient, new NegativeDelayNotice(), Token)).ConfigureAwait(true);

        var fastWorker = new Worker(queue, new WorkerOptions { Connection = "fast", Queues = ["sms"], Tries = 5 });
        var mailWorker = new Worker(queue, new WorkerOptions { Connection = "main", Queues = ["emails"], Tries = 5 });

        // ViaQueues + ViaConnections + ViaDelays + AfterCommit route mail to main:emails (+10s) and text to fast:sms.
        await notifier.SendAsync(recipient, new RoutedMiddlewareNotice { AllowText = false }, Token).ConfigureAwait(true);
        Assert.Equal((1L, 1L), (await primary.SizeAsync("emails", Token).ConfigureAwait(true), await fast.SizeAsync("sms", Token).ConfigureAwait(true)));

        // fast:sms runs immediately; ShouldSendAsync returns false for text so transport receives nothing, middleware still runs.
        Assert.Equal(JobOutcome.Succeeded, await fastWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Empty(transport.Sent);
        Assert.Equal(["mw:before:text", "mw:after:text"], journal.Entries);

        // Advance past mail's 10s ViaDelays and process main:emails; mail delivers with middleware.
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(JobOutcome.Succeeded, await mailWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(Notification.Mail, Assert.Single(transport.Sent).Channel);
        Assert.Contains("mw:before:mail", journal.Entries);

        // Skip middleware prevents delivery without failing job.
        transport.Clear();
        await notifier.SendAsync(recipient, new RoutedMiddlewareNotice { SkipMail = true }, Token).ConfigureAwait(true);
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(JobOutcome.Succeeded, await mailWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Empty(transport.Sent);

        // MaxExceptions = 2 fails after 2 unhandled exceptions even though worker Tries = 5.
        await using var failingProvider = new ServiceCollection()
            .AddSingleton<INotificationTransport>(new FailingNotificationTransport())
            .AddSingleton(journal)
            .BuildServiceProvider();
        var failingDriver = new FakeQueueDriver { RequeueOnRelease = true };
        var failingQueue = BuildQueue(clock, failingDriver, failingProvider);
        var failingNotifier = new Notifier(failingQueue, new DispatchOptions());
        await failingNotifier.SendAsync(recipient, new MaxExceptionsNotice(), Token).ConfigureAwait(true);
        var failingWorker = new Worker(failingQueue, new WorkerOptions { Tries = 5 });
        Assert.Equal(JobOutcome.Released, await failingWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(JobOutcome.Failed, await failingWorker.RunNextAsync(Token).ConfigureAwait(true));
    }

    [Fact]
    public async Task OnDemandRoutingCustomChannelsRecipientEqualityAndNotificationFakeWork()
    {
        var r1 = new Recipient("u1")
        {
            Email = "u1@example.test",
            Phone = "+1555",
            Routes = new Dictionary<string, string> { ["webhook"] = "https://hooks.example.test/1" },
        };
        var r2 = new Recipient("u1")
        {
            Email = "u1@example.test",
            Phone = "+1555",
            Routes = new Dictionary<string, string> { ["webhook"] = "https://hooks.example.test/1" },
        };
        Assert.Equal(r1, r2);
        Assert.Equal(r1.GetHashCode(), r2.GetHashCode());
        Assert.NotEqual(r1, r1 with { Routes = new Dictionary<string, string> { ["webhook"] = "https://hooks.example.test/2" } });
        Assert.False(EqualityComparer<Recipient>.Default.Equals(r1, null));
        Assert.Equal("u1@example.test", r1.RouteFor(Notification.Mail));
        Assert.Equal("+1555", r1.RouteFor(Notification.Text));
        Assert.Equal("u1", r1.RouteFor(Notification.Database));
        Assert.Equal("https://hooks.example.test/1", r1.RouteFor("webhook"));
        Assert.Null(r1.RouteFor("missing"));
        Assert.Throws<ArgumentException>(() => r1.RouteFor("  "));

        var services = Larasharp.Tests.Unit.JobProviderTests.Services();
        services.AddKeyedSingleton<INotificationChannel>("webhook", new WebhookChannel());
        var fake = NotificationFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();

        // On-demand anonymous recipient via fluent INotifier.Route(...) with custom channel + time zone.
        await notifier
            .Route(Notification.Mail, "guest@example.test")
            .Route("webhook", "https://hooks.example.test/guest")
            .TimeZone("Asia/Tokyo")
            .SendAsync(new OnDemandAlertNotice(), Token)
            .ConfigureAwait(true);

        fake.AssertSentOnDemand<OnDemandAlertNotice>(d => d.Channel == Notification.Mail && d.Route == "guest@example.test");
        fake.AssertSentOnDemand<OnDemandAlertNotice>(d => d.Channel == "webhook" && d.Route == "https://hooks.example.test/guest");
        fake.AssertSentOnDemandTimes<OnDemandAlertNotice>(2);
        fake.AssertNothingSentTo(new Recipient("u99") { Email = "u99@example.test" });

        // SendNowAsync and SendAsync(defaults) on OnDemandNotification also work.
        await notifier
            .Route(Notification.Mail, "now@example.test")
            .SendNowAsync(new OnDemandMailOnlyNotice(), Token)
            .ConfigureAwait(true);
        await notifier
            .Route(Notification.Mail, "opts@example.test")
            .SendAsync(new OnDemandMailOnlyNotice(), new DispatchOptions { Queue = "default" }, Token)
            .ConfigureAwait(true);
        fake.AssertSentOnDemandTimes<OnDemandMailOnlyNotice>(2);

        // Anonymous recipient without explicit database route fails clearly on database channel.
        var anon = notifier.Route(Notification.Mail, "guest@example.test").BuildRecipient();
        Assert.True(anon.IsAnonymous);
        Assert.Null(anon.RouteFor(Notification.Database));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            notifier.SendNowAsync(anon, new DatabaseOnlyNotice(), Token)).ConfigureAwait(true);

        // Failure assertions + Reset.
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentOnDemand<DatabaseOnlyNotice>());
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentOnDemandTimes<OnDemandAlertNotice>(99));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNothingSentTo(anon));

        fake.Reset();
        fake.AssertNothingSent();
        fake.AssertNothingSentTo(anon);
    }

    [Fact]
    public async Task SendNowSkipsChannelsWithoutARouteAndKeepsDeliveringToOtherChannelsAndRecipients()
    {
        var mailTransport = new ArrayMailTransport();
        var clock = new Clock();
        clock.Freeze(Now);
        var transport = new ArrayTransport(mailTransport, new MemoryNotificationStore(), clock);
        var queue = BuildQueue(clock, new FakeQueueDriver(), new ServiceCollection()
            .AddSingleton<INotificationTransport>(transport)
            .BuildServiceProvider());
        var notifier = new Notifier(queue, new DispatchOptions());
        var phoneOnly = new Recipient("phone-only") { Email = "  ", Phone = "+15550100" };
        var emailOnly = new Recipient("email-only") { Email = "email-only@example.test" };
        var unreachable = new Recipient("unreachable");

        await notifier.SendNowAsync([phoneOnly, unreachable, emailOnly], new MailAndTextNotice(), Token).ConfigureAwait(true);

        Assert.Equal(
            [("phone-only", Notification.Text, "+15550100"), ("email-only", Notification.Mail, "email-only@example.test")],
            transport.Sent.Select(delivery => (delivery.Recipient.Id, delivery.Channel, delivery.Route)));
        Assert.Equal("email-only@example.test", Assert.Single(mailTransport.Sent).To);
    }

    private static QueueManager BuildQueue(Clock clock, IQueueDriver driver, IServiceProvider services) =>
        new(new QueueSetup
        {
            Connections = [new QueueConnection("main", driver)],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(NotificationFeaturesTests).Assembly),
            Atomics = new MemoryAtomicStore(clock),
            Failed = new NullFailedJobStore(),
            Time = clock,
            Services = services,
        });

    private sealed class MailAndTextNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail, Text];
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("Subject", "Body");
        public override TextMessage ToText(Recipient recipient, NotificationFormat format) => new("Body");
    }

    private sealed class RichMetaNotice(bool IncludeFromName, bool IncludeTags, bool IncludeMetadata) : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail, Database];

        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) =>
            new("Invoice", "Body")
            {
                FromName = IncludeFromName ? "Billing Bot" : null,
                Tags = IncludeTags ? ["billing", "priority"] : [],
                Metadata = IncludeMetadata ? new Dictionary<string, string> { ["invoice_id"] = "inv-77" } : new Dictionary<string, string>(),
            };

        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) =>
            new("""{"ok":true}""", "billing.invoice");
    }

    private sealed class RoutedMiddlewareNotice : Notification
    {
        public bool AllowText { get; init; } = true;
        public bool SkipMail { get; init; }

        protected internal override bool? AfterCommit => false;

        protected internal override IReadOnlyDictionary<string, string> ViaQueues =>
            new Dictionary<string, string> { [Mail] = "emails", [Text] = "sms" };

        protected internal override IReadOnlyDictionary<string, string> ViaConnections =>
            new Dictionary<string, string> { [Text] = "fast" };

        protected internal override IReadOnlyDictionary<string, TimeSpan> ViaDelays =>
            new Dictionary<string, TimeSpan> { [Mail] = TimeSpan.FromSeconds(10) };

        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail, Text];

        public override Task<bool> ShouldSendAsync(Recipient recipient, string channel, CancellationToken cancellationToken) =>
            Task.FromResult(channel != Text || AllowText);

        public override IReadOnlyList<IJobMiddleware> Middleware(Recipient recipient, string channel) =>
        [
            new TraceMiddleware(channel),
            Skip.When(channel == Mail && SkipMail),
        ];

        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("Routed", "Mail");
        public override TextMessage ToText(Recipient recipient, NotificationFormat format) => new("SMS");
    }

    private sealed class NegativeDelayNotice : Notification
    {
        protected internal override IReadOnlyDictionary<string, TimeSpan> ViaDelays =>
            new Dictionary<string, TimeSpan> { [Mail] = TimeSpan.FromSeconds(-1) };

        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail];
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("S", "B");
    }

    private sealed class MaxExceptionsNotice : Notification
    {
        protected internal override int? Tries => 5;
        protected internal override int? MaxExceptions => 2;
        protected internal override bool FailOnTimeout => true;

        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail];
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("Boom", "Body");
    }

    private sealed class OnDemandAlertNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail, "webhook"];
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("Alert", "Guest mail");
    }

    private sealed class OnDemandMailOnlyNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail];
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("Direct", "Guest mail");
    }

    private sealed class DatabaseOnlyNotice : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Database];
        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) => new("{}");
    }

    private sealed class WebhookChannel : INotificationChannel
    {
        public Delivery Render(Notification notification, Recipient recipient, NotificationFormat format)
        {
            var route = recipient.RouteFor("webhook") ?? throw new InvalidOperationException("Missing webhook route.");
            return new Delivery(JobRegistry.NameOf(notification.GetType()), "webhook", recipient, route, "Webhook", "payload");
        }
    }

    private sealed class TraceMiddleware(string channel) : IJobMiddleware
    {
        public async Task HandleAsync(JobContext context, Func<Task> next)
        {
            var journal = context.Services?.GetService<Journal>();
            journal?.Add($"mw:before:{channel}");
            await next().ConfigureAwait(false);
            journal?.Add($"mw:after:{channel}");
        }
    }

    private sealed class FailingNotificationTransport : INotificationTransport
    {
        public Task SendAsync(Delivery delivery, CancellationToken cancellationToken) =>
            Task.FromException(new InvalidOperationException("transport boom"));
    }
}

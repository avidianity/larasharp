using Larasharp.Framework.Foundation;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Microsoft.Extensions.Logging.Abstractions;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using System.Collections.Frozen;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications;

public sealed class NotificationChannelTests
{
    private static readonly NotificationFormat Format = new(TimeZoneInfo.Utc);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsMissingOrWhitespaceEmailRoute(string? email)
    {
        var recipient = new Recipient("user-1") { Email = email, Phone = "+15550100" };
        var error = Assert.Throws<InvalidOperationException>(() =>
            NotificationChannel.Mail.Render(new SampleNotification(), recipient, Format));
        Assert.Contains("user-1", error.Message, StringComparison.Ordinal);
        Assert.Contains(Notification.Mail, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsMissingOrWhitespacePhoneRoute(string? phone)
    {
        var recipient = new Recipient("user-2") { Email = "user@example.test", Phone = phone };
        var error = Assert.Throws<InvalidOperationException>(() =>
            NotificationChannel.Text.Render(new SampleNotification(), recipient, Format));
        Assert.Contains("user-2", error.Message, StringComparison.Ordinal);
        Assert.Contains(Notification.Text, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsUnsupportedNotificationForms()
    {
        var recipient = new Recipient("user-3") { Email = "user@example.test", Phone = "+15550100" };
        var notification = new BareNotification();
        Assert.Throws<NotSupportedException>(() => NotificationChannel.Mail.Render(notification, recipient, Format));
        Assert.Throws<NotSupportedException>(() => NotificationChannel.Text.Render(notification, recipient, Format));
    }

    [Fact]
    public async Task RejectsUnknownNotificationChannel()
    {
        var registry = new JobRegistry().Add(typeof(SampleNotification), typeof(SendNotificationJob));
        await using var services = new ServiceCollection()
            .AddSingleton<INotificationTransport>(new ArrayTransport(new ArrayMailTransport()))
            .BuildServiceProvider();
        var setup = new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Services = services,
        };
        var runtime = new JobRuntime(setup);
        var job = new SendNotificationJob
        {
            Channel = "carrier-pigeon",
            Recipient = new Recipient("user-4") { Email = "user@example.test" },
            Notification = JobRegistry.NameOf(typeof(SampleNotification)),
            Data = JobRegistry.Serialize(new SampleNotification()),
        };
        var payload = new JobPayload
        {
            Id = Guid.NewGuid(),
            Job = JobRegistry.NameOf(typeof(SendNotificationJob)),
            Data = JobRegistry.Serialize(job),
        };
        var token = TestContext.Current.CancellationToken;
        var context = new JobContext(payload, "sync", runtime, token);
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => job.HandleAsync(context, token));
        Assert.Contains("carrier-pigeon", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Notification.Mail)]
    [InlineData(Notification.Text)]
    public async Task QueuedDeliverySkipsRecipientsWithoutARoute(string channel)
    {
        var registry = new JobRegistry().Add(typeof(SampleNotification), typeof(SendNotificationJob));
        var transport = new ArrayTransport(new ArrayMailTransport());
        await using var services = new ServiceCollection()
            .AddSingleton<INotificationTransport>(transport)
            .BuildServiceProvider();
        var setup = new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Services = services,
        };
        var runtime = new JobRuntime(setup);
        var job = new SendNotificationJob
        {
            Channel = channel,
            Recipient = new Recipient("user-no-route") { Email = " ", Phone = "" },
            Notification = JobRegistry.NameOf(typeof(SampleNotification)),
            Data = JobRegistry.Serialize(new SampleNotification()),
        };
        var payload = new JobPayload
        {
            Id = Guid.NewGuid(),
            Job = JobRegistry.NameOf(typeof(SendNotificationJob)),
            Data = JobRegistry.Serialize(job),
        };
        var token = TestContext.Current.CancellationToken;

        await job.HandleAsync(new JobContext(payload, "sync", runtime, token), token);

        Assert.Empty(transport.Sent);
    }

    [Fact]
    public async Task TransportsHonorCancelledTokensOnNonMailPaths()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var delivery = new Delivery("sample", Notification.Text, new Recipient("user-5") { Phone = "+15550100" }, "+15550100", "", "Hi");

        var arrayTransport = new ArrayTransport();
        await Assert.ThrowsAsync<OperationCanceledException>(() => arrayTransport.SendAsync(delivery, cancelled.Token));
        Assert.Empty(arrayTransport.Sent);

        var logTransport = new LogTransport(NullLogger.Instance);
        await Assert.ThrowsAsync<OperationCanceledException>(() => logTransport.SendAsync(delivery, cancelled.Token));
    }

    [Fact]
    public async Task ArrayTransportDoesNotRecordMailCancelledByMailSending()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEventDispatcher>(new InlineEventDispatcher(e =>
        {
            if (e is MailSending sending)
                sending.Cancel();
        }));
        await using var provider = services.BuildServiceProvider();

        var mailTransport = new ArrayMailTransport { Scopes = provider.GetRequiredService<IServiceScopeFactory>() };
        var notificationTransport = new ArrayTransport(mailTransport);
        var delivery = new Delivery("sample", Notification.Mail, new Recipient("user-6") { Email = "user@example.test" }, "user@example.test", "Subj", "Body");

        await notificationTransport.SendAsync(delivery, TestContext.Current.CancellationToken);
        Assert.Empty(mailTransport.Sent);
        Assert.Empty(notificationTransport.Sent);
    }

    [Fact]
    public async Task DispatchesNotificationSendingAndSentEventsAndHonorsCancel()
    {
        var seen = new List<object>();
        var cancel = false;
        var transport = new ArrayTransport();
        var registry = new JobRegistry().Add(typeof(SampleNotification), typeof(SendNotificationJob));
        await using var services = new ServiceCollection()
            .AddSingleton<INotificationTransport>(transport)
            .AddSingleton<IEventDispatcher>(new InlineEventDispatcher(e =>
            {
                seen.Add(e);
                if (cancel && e is NotificationSending sending)
                    sending.Cancel();
            }))
            .BuildServiceProvider();
        var setup = new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Services = services,
        };
        var runtime = new JobRuntime(setup);
        var recipient = new Recipient("user-7") { Email = "user@example.test", Phone = "+15550100" };
        var job = new SendNotificationJob
        {
            Channel = Notification.Text,
            Recipient = recipient,
            Notification = JobRegistry.NameOf(typeof(SampleNotification)),
            Data = JobRegistry.Serialize(new SampleNotification()),
        };
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = JobRegistry.NameOf(typeof(SendNotificationJob)), Data = JobRegistry.Serialize(job) };
        var token = TestContext.Current.CancellationToken;
        var context = new JobContext(payload, "sync", runtime, token);

        await job.HandleAsync(context, token);
        Assert.Single(transport.Sent);
        Assert.Equal(2, seen.Count);
        Assert.IsType<NotificationSending>(seen[0]);
        var sent = Assert.IsType<NotificationSent>(seen[1]);
        Assert.Equal(Notification.Text, sent.Channel);
        Assert.Equal("user-7", sent.Recipient.Id);

        seen.Clear();
        cancel = true;
        await job.HandleAsync(context, token);
        Assert.Single(transport.Sent);
        var cancelledEvent = Assert.IsType<NotificationSending>(Assert.Single(seen));
        Assert.True(cancelledEvent.Cancelled);
    }

    [Fact]
    public async Task ForwardsNotificationQueueHooksThroughSendNotificationJob()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 5, 1, 12, 0, 0, TimeSpan.Zero));
        var registry = new JobRegistry().Add(typeof(ConfiguredNotification), typeof(SendNotificationJob));
        var fakeQueue = new Larasharp.Framework.Testing.QueueFake(registry);
        var manager = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("fake", fakeQueue)],
            Default = "fake",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
        });
        var notifier = new Notifier(manager, new DispatchOptions { Connection = "fake", Queue = "default" });
        var recipient = new Recipient("user-8") { Phone = "+15550100" };
        var token = TestContext.Current.CancellationToken;

        await notifier.SendAsync(recipient, new ConfiguredNotification { Tag = "important" }, token);

        var pushed = Assert.Single(fakeQueue.Payloads);
        Assert.Equal(5, pushed.MaxTries);
        Assert.Equal(45, pushed.Timeout);
        Assert.Equal([10, 30], pushed.Backoff);
        Assert.Equal(clock.Now().AddMinutes(15), pushed.RetryUntil);

        ConfiguredNotification.LastFailedTag = null;
        var deserialized = (SendNotificationJob)registry.Deserialize(pushed.Job, pushed.Data);
        Assert.Null(deserialized.Tries);
        Assert.Null(deserialized.Timeout);
        Assert.Null(deserialized.Backoff);
        Assert.Null(deserialized.RetryUntil(clock.Now()));
        Assert.Equal(clock.Now().AddMinutes(15), deserialized.RetryUntil(clock.Now(), registry));
        Assert.Equal(clock.Now().AddMinutes(15), deserialized.RefreshRetryUntil(clock.Now(), registry));
        var live = new SendNotificationJob
        {
            Channel = Notification.Text,
            Recipient = recipient,
            Notification = JobRegistry.NameOf(typeof(ConfiguredNotification)),
            Data = "{}",
            Instance = new ConfiguredNotification { Tag = "live" },
        };
        Assert.Equal(clock.Now().AddMinutes(15), live.RetryUntil(clock.Now(), registry));
        var context = new JobContext(pushed, "fake", manager.Runtime, token);
        await deserialized.FailedAsync(context, new InvalidOperationException("boom"), token);
        Assert.Equal("important", ConfiguredNotification.LastFailedTag);
        await new SampleNotification().FailedAsync(context, new InvalidOperationException("noop"), token);

        var directTransport = new ArrayTransport(new StubMailTransport());
        await directTransport.SendAsync(new Delivery("Sample", Notification.Mail, recipient, "a@example.test", "Sub", "Body"), token);
        Assert.Single(directTransport.Sent);
    }

    [Fact]
    public async Task NotifierRejectsUnregisteredNotificationBeforeQueueing()
    {
        var registry = new JobRegistry().Add(typeof(SendNotificationJob));
        var fakeQueue = new Larasharp.Framework.Testing.QueueFake(registry);
        var manager = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("fake", fakeQueue)],
            Default = "fake",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
        });
        var notifier = new Notifier(manager, new DispatchOptions { Connection = "fake", Queue = "default" });
        var recipient = new Recipient("user-unreg") { Email = "user@example.test", Phone = "+15550100" };

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            notifier.SendAsync(recipient, new SampleNotification(), TestContext.Current.CancellationToken));
        Assert.Empty(fakeQueue.Payloads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendNotificationJobSkipsNotificationSentWhenMailSendingCancelsDelivery(bool useLog)
    {
        var seen = new List<object>();
        var registry = new JobRegistry().Add(typeof(SampleNotification), typeof(SendNotificationJob));
        var collection = new ServiceCollection();
        collection.AddSingleton<IEventDispatcher>(new InlineEventDispatcher(e =>
        {
            seen.Add(e);
            if (e is MailSending sending)
                sending.Cancel();
        }));
        collection.AddSingleton<IMailTransport>(sp => new ArrayMailTransport { Scopes = sp.GetRequiredService<IServiceScopeFactory>() });
        collection.AddSingleton<INotificationTransport>(sp => useLog
            ? new LogTransport(NullLogger.Instance, sp.GetRequiredService<IMailTransport>())
            : new ArrayTransport(sp.GetRequiredService<IMailTransport>()));
        await using var services = collection.BuildServiceProvider();
        var runtime = new JobRuntime(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Services = services,
        });
        var job = new SendNotificationJob
        {
            Channel = Notification.Mail,
            Recipient = new Recipient("user-9") { Email = "user@example.test" },
            Notification = JobRegistry.NameOf(typeof(SampleNotification)),
            Data = JobRegistry.Serialize(new SampleNotification()),
        };
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = JobRegistry.NameOf(typeof(SendNotificationJob)), Data = JobRegistry.Serialize(job) };
        var token = TestContext.Current.CancellationToken;

        await job.HandleAsync(new JobContext(payload, "sync", runtime, token), token);

        Assert.Equal(2, seen.Count);
        Assert.IsType<NotificationSending>(seen[0]);
        var mailSending = Assert.IsType<MailSending>(seen[1]);
        Assert.True(mailSending.Cancelled);
        Assert.DoesNotContain(seen, e => e is NotificationSent);
    }

    [Fact]
    public async Task SendNotificationJobBindsActiveScopeSoSharedLogContextReachesLogMailTransport()
    {
        var entries = new List<LogEntry>();
        var logDriver = new RecordingLogDriver(entries);
        var logOptions = new LogOptions("single", ["single"], 1,
            new Dictionary<string, Severity>(StringComparer.Ordinal) { ["single"] = Severity.Debug }.ToFrozenDictionary(StringComparer.Ordinal));
        var clock = new Clock();
        var registry = new JobRegistry().Add(typeof(SampleNotification), typeof(SendNotificationJob));
        var scopeIds = new List<int>();
        var collection = new ServiceCollection();
        collection.AddScoped(_ => new Log(logOptions, clock, new LogContext("req-1", "1.0", "1.0", null), _ => logDriver));
        collection.AddScoped<Larasharp.Framework.Foundation.Contracts.IStructuredLog>(sp => sp.GetRequiredService<Log>());
        collection.AddScoped<IEventDispatcher>(sp => new InlineEventDispatcher(e =>
        {
            var log = sp.GetRequiredService<Log>();
            scopeIds.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(log));
            if (e is NotificationSending)
                log.ShareContext("correlation", "notif-42");
        }));
        collection.AddSingleton<IMailTransport>(sp => new LogMailTransport(sp.GetRequiredService<IServiceScopeFactory>()));
        collection.AddSingleton<INotificationTransport>(sp => new LogTransport(NullLogger.Instance, sp.GetRequiredService<IMailTransport>()));
        await using var services = collection.BuildServiceProvider();
        var runtime = new JobRuntime(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Services = services,
        });
        var job = new SendNotificationJob
        {
            Channel = Notification.Mail,
            Recipient = new Recipient("user-10") { Email = "user@example.test" },
            Notification = JobRegistry.NameOf(typeof(SampleNotification)),
            Data = JobRegistry.Serialize(new SampleNotification()),
        };
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = JobRegistry.NameOf(typeof(SendNotificationJob)), Data = JobRegistry.Serialize(job) };
        var token = TestContext.Current.CancellationToken;

        await job.HandleAsync(new JobContext(payload, "sync", runtime, token), token);

        var entry = Assert.Single(entries);
        Assert.Equal("mail.logged", entry.EventName);
        Assert.Contains("notif-42", entry.Json, StringComparison.Ordinal);
        Assert.True(scopeIds.Count >= 3);
        Assert.Single(scopeIds.Distinct());
    }

    [Fact]
    public async Task SendNotificationJobHandlesActiveScopeNullServicesAndKeyedChannel()
    {
        var registry = new JobRegistry().Add(typeof(SampleNotification), typeof(SendNotificationJob));
        var transport = new ArrayTransport();
        var token = TestContext.Current.CancellationToken;

        await using var services = new ServiceCollection()
            .AddSingleton<INotificationTransport>(transport)
            .AddKeyedSingleton<INotificationChannel>("custom", new CustomChannel())
            .BuildServiceProvider();
        var runtime = new JobRuntime(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Services = services,
        });
        var customJob = new SendNotificationJob
        {
            Channel = "custom",
            Recipient = new Recipient("user-11") { Email = "user@example.test" },
            Notification = JobRegistry.NameOf(typeof(SampleNotification)),
            Data = JobRegistry.Serialize(new SampleNotification()),
        };
        var customPayload = new JobPayload { Id = Guid.NewGuid(), Job = JobRegistry.NameOf(typeof(SendNotificationJob)), Data = JobRegistry.Serialize(customJob) };
        await ServiceScope.RunAsync(new ApplicationServices(services), () =>
            customJob.HandleAsync(new JobContext(customPayload, "sync", runtime, token), token));
        Assert.Equal("custom-route", Assert.Single(transport.Sent).Route);

        var bareTransport = new ArrayTransport();
        var bareRuntime = new JobRuntime(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Services = new TransportOnlyProvider(bareTransport),
        });
        var textJob = new SendNotificationJob
        {
            Channel = Notification.Text,
            Recipient = new Recipient("user-12") { Phone = "+15550100" },
            Notification = JobRegistry.NameOf(typeof(SampleNotification)),
            Data = JobRegistry.Serialize(new SampleNotification()),
        };
        var textPayload = new JobPayload { Id = Guid.NewGuid(), Job = JobRegistry.NameOf(typeof(SendNotificationJob)), Data = JobRegistry.Serialize(textJob) };
        await textJob.HandleAsync(new JobContext(textPayload, "sync", bareRuntime, token), token);
        Assert.Single(bareTransport.Sent);

        var nullRuntime = new JobRuntime(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
        });
        await Assert.ThrowsAsync<MissingMethodException>(() =>
            textJob.HandleAsync(new JobContext(textPayload, "sync", nullRuntime, token), token));

        await using var validated = new ServiceCollection()
            .AddScoped<INotificationTransport>(_ => transport)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var scopedRuntime = new JobRuntime(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Services = validated,
        });
        await textJob.HandleAsync(new JobContext(textPayload, "sync", scopedRuntime, token), token);
        Assert.Equal(2, transport.Sent.Count);
    }

    private sealed class TransportOnlyProvider(INotificationTransport transport) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(INotificationTransport) ? transport : null;
    }

    private sealed class RecordingLogDriver(List<LogEntry> entries) : ILogDriver
    {
        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
        {
            entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class CustomChannel : INotificationChannel
    {
        public Delivery Render(Notification notification, Recipient recipient, NotificationFormat format) =>
            new(JobRegistry.NameOf(notification.GetType()), "custom", recipient, "custom-route", "", "custom-body");
    }

    private sealed class StubMailTransport : IMailTransport
    {
        public Task SendAsync(Email email, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ConfiguredNotification : Notification
    {
        internal static string? LastFailedTag { get; set; }
        public required string Tag { get; init; }
        protected internal override int? Tries => 5;
        protected internal override TimeSpan? Timeout => TimeSpan.FromSeconds(45);
        protected internal override IReadOnlyList<TimeSpan>? Backoff => [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
        protected internal override DateTimeOffset? RetryUntil(DateTimeOffset now) => now.AddMinutes(15);
        public override IReadOnlyList<string> Via(Recipient recipient) => [Text];
        public override TextMessage ToText(Recipient recipient, NotificationFormat format) => new(Tag);
        public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
        {
            LastFailedTag = Tag;
            return Task.CompletedTask;
        }
    }

    private sealed class InlineEventDispatcher(Action<object> onDispatch) : IEventDispatcher
    {
        public Task DispatchAsync(object value, CancellationToken cancellationToken)
        {
            onDispatch(value);
            return Task.CompletedTask;
        }

        public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) => work();

        public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) => work();
    }

    private sealed class SampleNotification : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail, Text];
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("Subject", "Body");
        public override TextMessage ToText(Recipient recipient, NotificationFormat format) => new("Body");
    }

    private sealed class BareNotification : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail];
    }
}

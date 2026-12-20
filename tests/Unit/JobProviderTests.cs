using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Events;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Events;
using Larasharp.Tests.Support.Notifications;
using Larasharp.Tests.Support.Queue;
using StackExchange.Redis;
using Xunit;
using static Larasharp.Tests.Support.Events.ReceiptEvents;

namespace Larasharp.Tests.Unit;

public sealed class JobProviderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static Recipient Buyer => new("buyer") { Email = "buyer@example.test", Phone = "+15550100" };
    private static InvoiceReady Invoice => new() { DueAt = DateTimeOffset.UnixEpoch };

    [Fact]
    public async Task CustomConnectionReceivesJobsAndKeepsBuiltInConnections()
    {
        var services = Services();
        services.AddSingleton<QueueFake>();
        services.AddSingleton(provider => new QueueConnection("audit", provider.GetRequiredService<QueueFake>()) { Queue = "invoices" });
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
        var notifier = new Notifier(queue, new DispatchOptions { Connection = "audit" });

        await notifier.SendAsync(Buyer, Invoice, Token);

        var driver = root.GetRequiredService<QueueFake>();
        Assert.Equal(["mail", "text"], driver.Pushed<SendNotificationJob>().Select(job => job.Channel));
        Assert.All(driver.Payloads, payload => Assert.Equal("invoices", payload.Queue));
        Assert.Equal("sync", queue.Connection(null).Name);
        Assert.Equal("null", queue.Connection("null").Name);
    }

    [Fact]
    public async Task CustomConnectionCanBeTheConfiguredDefault()
    {
        var services = Services("custom");
        var fake = new QueueFake(JobDiscovery.Discover(typeof(JobProviderTests).Assembly));
        services.AddSingleton(new QueueConnection("custom", fake));
        await using var root = services.BuildServiceProvider(validateScopes: true);
        await new QueueServiceProvider().BootAsync(root, Token);
        using var scope = root.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Notifier>().SendAsync(Buyer, Invoice, Token);
        fake.AssertPushed<SendNotificationJob>();
    }

    [Fact]
    public async Task SecondaryRedisConnectsOnlyWhenRequested()
    {
        var services = Services();
        var unavailable = new IOException("Redis unavailable");
        services.AddSingleton<ConnectionMultiplexer>(_ => throw unavailable);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        await new QueueServiceProvider().BootAsync(root, Token);
        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
        await scope.ServiceProvider.GetRequiredService<Notifier>().SendAsync(Buyer, Invoice, Token);

        var error = await Assert.ThrowsAsync<IOException>(() => queue.SizeAsync(null, "redis", Token));
        Assert.Same(unavailable, error);
    }

    [Fact]
    public async Task DefaultRedisMustConnectAtBoot()
    {
        var services = Services("redis");
        var unavailable = new IOException("Redis unavailable");
        services.AddSingleton<ConnectionMultiplexer>(_ => throw unavailable);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        var error = await Assert.ThrowsAsync<IOException>(() => new QueueServiceProvider().BootAsync(root, Token));
        Assert.Same(unavailable, error);
    }

    [Fact]
    public async Task BootRejectsUnregisteredConnections()
    {
        await using var root = Services("missing").BuildServiceProvider(validateScopes: true);
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => new QueueServiceProvider().BootAsync(root, Token));
        Assert.Equal("QUEUE_CONNECTION", exception.Message);
    }

    [Fact]
    public async Task BootRejectsDuplicateConnectionNames()
    {
        var services = Services();
        services.AddSingleton(new QueueConnection("sync", new QueueFake(new JobRegistry())));
        await using var root = services.BuildServiceProvider(validateScopes: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new QueueServiceProvider().BootAsync(root, Token));
    }

    [Fact]
    public void OldPayloadNamesResolveWithoutDuplicatingDiscoveredTypes()
    {
        const string root = "Larasharp.";
        var registry = new JobRegistry().Add(typeof(SendNotificationJob));
        Assert.Equal(typeof(SendNotificationJob), registry.Resolve(root + "Platform.Notifications.SendNotificationJob"));
        Assert.Equal(root + "Host.Modules.App.Example", JobRegistry.LegacyName(root + "App.Modules.App.Example"));
        Assert.Null(JobRegistry.LegacyName("Other.App.Example"));
        Assert.Single(registry.Types);
        Assert.Throws<KeyNotFoundException>(() => registry.Resolve(root + "Host.Unknown"));
    }

    [Fact]
    public async Task OnlyTheMailChannelReachesTheMailTransport()
    {
        var services = Services();
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Notifier>().SendAsync(Buyer, Invoice, Token);

        var mail = Assert.IsType<ArrayMailTransport>(root.GetRequiredService<IMailTransport>());
        var notifications = Assert.IsType<ArrayTransport>(root.GetRequiredService<INotificationTransport>());
        Assert.Equal(new Email(Buyer.Email!, "Invoice ready", "Due 1970-01-01 00:00"), Assert.Single(mail.Sent));
        Assert.Equal(["mail", "text"], notifications.SentTo<InvoiceReady>(Buyer).Select(message => message.Channel));
    }

    [Fact]
    public async Task MailFakeCapturesDirectAndQueuedMailWithoutText()
    {
        var services = Services();
        var fake = new MailFake();
        services.AddSingleton<IMailTransport>(fake);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        fake.AssertNothingSent();
        var email = new Email("support@example.test", "Direct", "Hello");
        await root.GetRequiredService<IMailTransport>().SendAsync(email, Token);
        await scope.ServiceProvider.GetRequiredService<Notifier>().SendAsync(Buyer, Invoice, Token);

        fake.AssertSentTo(email.To);
        fake.AssertSentTo(Buyer.Email!, message => message.Subject == "Invoice ready");
        Assert.Equal(2, fake.Sent.Count);
        Assert.Throws<InvalidOperationException>(fake.AssertNothingSent);
    }

    [Fact]
    public async Task NotificationFakeInterceptsDeliveriesInFreshJobScopes()
    {
        var services = Services();
        var fake = new NotificationFake();
        services.AddSingleton<INotificationTransport>(fake);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();

        fake.AssertNothingSent();
        await scope.ServiceProvider.GetRequiredService<Notifier>().SendAsync(Buyer, Invoice, Token);
        fake.AssertSentTo<InvoiceReady>(Buyer);
        Assert.Equal(2, fake.SentTo<InvoiceReady>(Buyer).Count);
        Assert.Empty(Assert.IsType<ArrayMailTransport>(root.GetRequiredService<IMailTransport>()).Sent);
    }

    [Fact]
    public async Task ListenersResolveDependenciesAndSchedulersShareOneSchedule()
    {
        var services = Services();
        services.AddSingleton<Journal>();
        services.AddSingleton<HashSet<int>>();
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var first = root.CreateScope();
        using var second = root.CreateScope();
        var events = first.ServiceProvider.GetRequiredService<IEventDispatcher>();
        await events.DispatchAsync(new OrderShipped(7), Token);

        Assert.Equal(["audit:7", "email:7"], root.GetRequiredService<Journal>().Entries);
        Assert.NotSame(first.ServiceProvider.GetRequiredService<Scheduler>(), second.ServiceProvider.GetRequiredService<Scheduler>());
        Assert.Same(root.GetRequiredService<Schedule>(), first.ServiceProvider.GetRequiredService<Schedule>());
    }

    [Fact]
    public async Task DispatchesEachMatchingListenerOnce()
    {
        var services = Services();
        services.AddSingleton<Journal>();
        services.AddScoped(provider => new InlineReceipt(provider.GetRequiredService<Journal>()));
        services.AddScoped(provider => new QueuedReceipt(provider.GetRequiredService<Journal>()));
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchAsync(new Receipt(42), Token);
        Assert.Equal(["inline:42", "queued:42"], root.GetRequiredService<Journal>().Entries);
    }

    [Fact]
    public async Task InterfaceOnlyPayloadsRoundTripAndInlineEventsStayLocal()
    {
        var services = Services();
        services.AddSingleton<Journal>();
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var events = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();
        await events.DispatchAsync(new Ticket(7), Token);
        Assert.Equal(["inline:7", "queued:7"], root.GetRequiredService<Journal>().Entries);
        await Assert.ThrowsAsync<InvalidOperationException>(() => events.DispatchAsync(new PrivateTicket(8), Token));
    }

    [Fact]
    public async Task FakeReplacesAllNamedAndDefaultMailersBeforeResolution()
    {
        var services = Services();
        services.AddKeyedSingleton<IMailTransport>("custom", (_, _) => throw new InvalidOperationException("Unexpected transport"));
        var fake = MailFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        var direct = new Email("support@example.test", "Direct", "Hello");
        await root.GetRequiredService<IMailTransport>().SendAsync(direct, Token);
        foreach (var name in new[] { "array", "log", "smtp", "sendgrid", "custom" })
        {
            var email = direct with { Subject = name };
            await root.GetRequiredKeyedService<IMailTransport>(name).SendAsync(email, Token);
            Assert.Equal(email, Assert.Single(fake.SentVia(name)));
        }
        using var scope = root.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Notifier>().SendAsync(Buyer, Invoice, Token);
        fake.AssertSentTo(Buyer.Email!);
        Assert.Equal(7, fake.Sent.Count);
    }

    [Fact]
    public async Task OnlyAcceptedMailRaisesSent()
    {
        var services = Services();
        var events = new MailObserver();
        services.AddSingleton<IEventDispatcher>(events);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        var mail = root.GetRequiredKeyedService<IMailTransport>("array");
        var email = new Email("support@example.test", "Direct", "Hello");
        await mail.SendAsync(email with { Subject = "blocked" }, Token);
        Assert.Empty(Assert.IsType<ArrayMailTransport>(mail).Sent);
        await mail.SendAsync(email, Token);
        Assert.Equal(email, Assert.Single(Assert.IsType<ArrayMailTransport>(mail).Sent));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            root.GetRequiredKeyedService<IMailTransport>("log").SendAsync(email, Token));
        Assert.Equal(["sending", "sending", "sent", "sending"], events.Entries);
    }

    private sealed class MailObserver : IEventDispatcher
    {
        internal List<string> Entries { get; } = [];

        public Task DispatchAsync(object value, CancellationToken cancellationToken)
        {
            if (value is MailSending sending)
            {
                Entries.Add("sending");
                if (sending.Email.Subject == "blocked")
                    sending.Cancel();
            }
            else if (value is MailSent)
                Entries.Add("sent");
            return Task.CompletedTask;
        }

        public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) => work();

        public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) => work();
    }

    private static ServiceCollection Services(string connection = "sync")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(JobDiscovery.Discover(typeof(JobProviderTests).Assembly));
        services.AddSingleton<Func<IServiceProvider, Func<Task>, Task>>((_, run) => run());
        services.AddSingleton(Options(connection));
        new QueueServiceProvider().Register(services);
        new SchedulingServiceProvider().Register(services);
        new EventServiceProvider().Register(services);
        new MailServiceProvider().Register(services);
        new NotificationServiceProvider().Register(services);
        return services;
    }

    private static ApplicationOptions Options(string connection)
    {
        var root = ProjectRoot.Find(AppContext.BaseDirectory);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var defaults = File.ReadAllText(Path.Combine(root, ".env.example"));
            File.WriteAllText(Path.Combine(directory.FullName, ".env.example"),
                defaults.Replace("MAIL_MAILER=log", "MAIL_MAILER=array", StringComparison.Ordinal)
                    .Replace("QUEUE_CONNECTION=sync", $"QUEUE_CONNECTION={connection}", StringComparison.Ordinal)
                    + "\nREDIS_CONNECTION=localhost");
            return ApplicationOptions.LoadLocalDefaults(directory.FullName);
        }
        finally
        {
            directory.Delete(true);
        }
    }
}

using System.Diagnostics.CodeAnalysis;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Notifications;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class FakeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EventFakeThrowsInvalidOperationWhenForwardingDirectlyWithoutInner()
    {
        var services = new ServiceCollection();
        var fake = EventFake.Register(services, typeof(OtherEvent));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.DispatchAsync(new SampleEvent(), Token));
        await fake.DispatchAsync(new OtherEvent(), Token);
        fake.AssertDispatched<OtherEvent>();
        fake.AssertDispatchedCount(1);
        Assert.Throws<InvalidOperationException>(() => fake.AssertDispatchedCount(2));
    }

    [Fact]
    public async Task EventFakeRegisterWorksWithoutEventServiceProviderWhenFakingAllEvents()
    {
        var services = new ServiceCollection();
        var fake = EventFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();

        await dispatcher.DispatchAsync(new SampleEvent(), Token);
        fake.AssertDispatched<SampleEvent>();
        fake.AssertDispatchedCount(1);

        fake.Except(typeof(OtherEvent));
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(new OtherEvent(), Token));
    }

    [Fact]
    public void EventFakeRejectsNullEventTypes()
    {
        var inner = new DummyDispatcher();
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => new EventFake(inner, [null!]));
        Assert.Throws<ArgumentException>(() => EventFake.Only(inner, [null!]));
        Assert.Throws<ArgumentException>(() => EventFake.Register(services, [null!]));
        var fake = new EventFake(inner);
        Assert.Throws<ArgumentException>(() => fake.Except([null!]));
    }

    [Fact]
    public async Task EventFakeHonorsCancelledTokenWhenFaking()
    {
        var fake = new EventFake();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => fake.DispatchAsync(new SampleEvent(), cancelled.Token));
        fake.AssertNothingDispatched();
    }

    [Fact]
    public async Task MailFakeSupportsSentNotSentAndSentViaAssertions()
    {
        var services = JobProviderTests.Services();
        var fake = MailFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);

        fake.AssertNotSent();
        Assert.Throws<InvalidOperationException>(() => fake.AssertSent());

        var welcome = new Email("user@example.test", "Welcome", "Hello");
        await root.GetRequiredKeyedService<Framework.Mail.Contracts.IMailTransport>("smtp").SendAsync(welcome, Token);

        fake.AssertSent();
        fake.AssertSent(mail => mail.Subject == "Welcome");
        fake.AssertNotSent(mail => mail.Subject == "Other");
        fake.AssertSentVia("smtp");
        fake.AssertSentVia("smtp", mail => mail.To == "user@example.test");

        Action[] invalidAssertions =
        [
            () => fake.AssertNotSent(),
            () => fake.AssertSent(mail => mail.Subject == "Other"),
            () => fake.AssertSentVia("log"),
        ];
        foreach (var check in invalidAssertions)
            Assert.Throws<InvalidOperationException>(check);

        Action[] invalidArguments =
        [
            () => _ = fake.SentVia("  "),
            () => fake.AssertSentTo("  "),
            () => fake.AssertNotSentTo("  "),
        ];
        foreach (var check in invalidArguments)
            Assert.Throws<ArgumentException>(check);
    }

    [Fact]
    public async Task NotificationFakeSupportsTypedCrossRecipientAndCountAssertions()
    {
        var fake = new NotificationFake();
        var alice = new Recipient("alice") { Email = "alice@example.test" };
        var bob = new Recipient("bob") { Email = "bob@example.test" };
        var deliveryA = new Delivery(JobRegistry.NameOf(typeof(InvoiceReady)), Notification.Mail, alice, alice.Email!, "Sub", "Body");
        var deliveryB = new Delivery(JobRegistry.NameOf(typeof(InvoiceReady)), Notification.Text, bob, "+15550100", "", "Body");

        fake.AssertCount(0);
        fake.AssertNotSent<InvoiceReady>();
        Assert.Throws<ArgumentNullException>(() => fake.SentTo<InvoiceReady>(null!));

        await fake.SendAsync(deliveryA, Token);
        await fake.SendAsync(deliveryB, Token);

        Assert.Equal(2, fake.SentOf<InvoiceReady>().Count);
        fake.AssertCount(2);
        fake.AssertSentTimes<InvoiceReady>(2);
        fake.AssertSentTimes<InvoiceReady>(1, item => item.Channel == Notification.Mail);
        fake.AssertNotSent<InvoiceReady>(item => item.Channel == Notification.Database);

        Assert.Throws<InvalidOperationException>(() => fake.AssertCount(1));
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentTimes<InvoiceReady>(3));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotSent<InvoiceReady>());
    }

    [Fact]
    public async Task NotificationFakeDistinguishesAnonymousOnDemandRecipientsByRoute()
    {
        var fake = new NotificationFake();
        var alice = new Recipient(Recipient.AnonymousId)
        {
            Email = "a@example.com",
            Routes = new Dictionary<string, string>(StringComparer.Ordinal) { [Notification.Mail] = "a@example.com" },
        };
        var aliceEmailOnly = new Recipient(Recipient.AnonymousId) { Email = "a@example.com" };
        var bob = new Recipient(Recipient.AnonymousId)
        {
            Email = "b@example.com",
            Routes = new Dictionary<string, string>(StringComparer.Ordinal) { [Notification.Mail] = "b@example.com" },
        };
        var delivery = new Delivery(JobRegistry.NameOf(typeof(InvoiceReady)), Notification.Mail, alice, "a@example.com", "Sub", "Body");

        await fake.SendAsync(delivery, Token);

        fake.AssertSentTo<InvoiceReady>(alice);
        fake.AssertSentTo<InvoiceReady>(aliceEmailOnly);
        fake.AssertSentTimes<InvoiceReady>(alice, 1);
        fake.AssertNotSentTo<InvoiceReady>(bob);
        fake.AssertSentTimes<InvoiceReady>(bob, 0);
        fake.AssertNothingSentTo(bob);

        Assert.Throws<InvalidOperationException>(() => fake.AssertSentTo<InvoiceReady>(bob));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotSentTo<InvoiceReady>(alice));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNothingSentTo(alice));
    }

    [Fact]
    public async Task BroadcastFakeMatchesTypedAssertionsWhenBroadcastAsOverridesEventName()
    {
        var fake = new BroadcastFake();
        fake.AssertNotSent<AliasedOrderShipped>();
        fake.AssertSentTimes<AliasedOrderShipped>(0);

        await fake.BroadcastEventAsync(new AliasedOrderShipped(42), cancellationToken: Token);

        fake.AssertSent<AliasedOrderShipped>();
        fake.AssertSent<AliasedOrderShipped>(record => Equals(record.PlainPayload["OrderId"], 42));
        fake.AssertSentTimes<AliasedOrderShipped>(1);
        fake.AssertSent("order.shipped");
        fake.AssertNotSent<OtherBroadcastEvent>();

        Assert.Throws<InvalidOperationException>(() => fake.AssertNotSent<AliasedOrderShipped>());
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentTimes<AliasedOrderShipped>(2));
        Assert.Throws<InvalidOperationException>(() => fake.AssertSent<OtherBroadcastEvent>());

        await fake.BroadcastEventAsync(new OtherBroadcastEvent(1), cancellationToken: Token);
        fake.AssertSent<OtherBroadcastEvent>();
    }

    [Fact]
    public async Task QueueFakeGuardsConstructorPayloadAndCancellation()
    {
        Assert.Throws<ArgumentNullException>(() => new QueueFake(null!));

        var fake = new QueueFake(new JobRegistry());
        await Assert.ThrowsAsync<ArgumentNullException>(() => fake.PushAsync(null!, TimeSpan.Zero, Token));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = "sample", Data = "{}" };
        await Assert.ThrowsAsync<OperationCanceledException>(() => fake.PushAsync(payload, TimeSpan.Zero, cancelled.Token));
        fake.AssertNothingPushed();
    }

    [Fact]
    public async Task MailFakeBindsSettingsAndGlobalsWhenOnlyMailTransportIsResolved()
    {
        var unkeyedServices = JobProviderTests.Services();
        unkeyedServices.AddSingleton(new MailGlobals().AlwaysFrom("global@example.test").AlwaysTo("sink@example.test"));
        var unkeyedFake = MailFake.Register(unkeyedServices);
        await using (var root = unkeyedServices.BuildServiceProvider(validateScopes: true))
        {
            var transport = root.GetRequiredService<IMailTransport>();
            await transport.SendAsync(new Email("user@example.test", "Hi", "Body"), Token);
            Assert.Equal("global@example.test", unkeyedFake.Sent[0].From);
            Assert.Equal("sink@example.test", unkeyedFake.Sent[0].To);
            Assert.Equal("array", unkeyedFake.DefaultMailer);
        }

        var keyedServices = JobProviderTests.Services();
        keyedServices.AddSingleton(new MailGlobals().AlwaysFrom("keyed@example.test"));
        var keyedFake = MailFake.Register(keyedServices);
        await using (var root = keyedServices.BuildServiceProvider(validateScopes: true))
        {
            var smtp = root.GetRequiredKeyedService<IMailTransport>("smtp");
            await smtp.SendAsync(new Email("user@example.test", "Keyed", "Body"), Token);
            Assert.Equal("keyed@example.test", keyedFake.Sent[0].From);
            Assert.Equal("array", keyedFake.DefaultMailer);
        }
    }

    [Fact]
    public async Task EventFakeAssertListeningWorksWhenRegisteredViaDi()
    {
        var services = JobProviderTests.Services();
        var registry = services.Last(item => item.ServiceType == typeof(JobRegistry)).ImplementationInstance as JobRegistry;
        Assert.NotNull(registry);
        registry.Add(typeof(SampleListener));
        new EventServiceProvider().Register(services);
        var fake = EventFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();
        await dispatcher.DispatchAsync(new SampleEvent(), Token);

        fake.AssertListening<SampleEvent, SampleListener>();
        Assert.Throws<InvalidOperationException>(() => fake.AssertListening<OtherEvent, SampleListener>());
    }

    private sealed record SampleEvent;
    private sealed record OtherEvent;

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Registered in JobRegistry for EventFake.AssertListening verification.")]
    private sealed class SampleListener : IListener<SampleEvent>
    {
        public Task HandleAsync(SampleEvent value, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record AliasedOrderShipped(int OrderId) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new PrivateChannel($"orders.{OrderId}")];
        public string BroadcastAs() => "order.shipped";
    }

    private sealed record OtherBroadcastEvent(int Id) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("other")];
    }

    private sealed class DummyDispatcher : IEventDispatcher
    {
        public Task DispatchAsync(object value, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) => work();

        public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) => work();
    }
}

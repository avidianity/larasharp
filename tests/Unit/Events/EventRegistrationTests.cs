using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Events;

public sealed class EventRegistrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void DiscoveryNeedsAnUnkeyedRegistryInstanceBeforeRegisteringListeners()
    {
        var services = new ServiceCollection();
        var events = new EventServiceProvider();
        services.AddKeyedSingleton("other", new JobRegistry());
        Assert.Throws<InvalidOperationException>(() => events.Register(services));
        services.AddSingleton(_ => new JobRegistry());
        Assert.Throws<InvalidOperationException>(() => events.Register(services));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IEventDispatcher));
        services.AddSingleton(new JobRegistry());
        events.Register(services);
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IEventDispatcher));
    }

    [Fact]
    public async Task RuntimeListenersPersistAcrossDiScopesWithoutDuplicatingSubscribers()
    {
        var log = new List<string>();
        var services = EventDeferralTests.CreateEventServices();
        services.AddSingleton<IEventSubscriber>(new CountingSubscriber(log));
        await using var root = services.BuildServiceProvider(validateScopes: true);

        using (var bootScope = root.CreateScope())
        {
            var bootEvents = bootScope.ServiceProvider.GetRequiredService<EventDispatcher>();
            bootEvents.Listen<ScopedSignal>(signal => log.Add("boot:" + signal.Name));
        }

        using (var requestScope1 = root.CreateScope())
        {
            var events = requestScope1.ServiceProvider.GetRequiredService<IEventDispatcher>();
            await events.DispatchAsync(new ScopedSignal("r1"), Token).ConfigureAwait(true);
        }

        using (var requestScope2 = root.CreateScope())
        {
            var events = requestScope2.ServiceProvider.GetRequiredService<IEventDispatcher>();
            await events.DispatchAsync(new ScopedSignal("r2"), Token).ConfigureAwait(true);
        }

        Assert.Equal(["sub:r1", "boot:r1", "sub:r2", "boot:r2"], log);
    }

    private sealed record ScopedSignal(string Name);

    private sealed class CountingSubscriber(List<string> log) : IEventSubscriber
    {
        public void Subscribe(EventDispatcher events) =>
            events.Listen<ScopedSignal>(signal => log.Add("sub:" + signal.Name));
    }
}

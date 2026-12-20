using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Events;

public sealed class EventRegistrationTests
{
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
}

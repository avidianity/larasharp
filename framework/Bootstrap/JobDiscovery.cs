using Larasharp.Framework.Events;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using System.Reflection;

namespace Larasharp.Framework.Bootstrap;

public static class JobDiscovery
{
    /// <summary>Registers every concrete job, listener, event and notification type in the assemblies.</summary>
    /// <param name="assemblies">The assemblies to scan.</param>
    /// <returns>The registry with the discovered types.</returns>
    public static JobRegistry Discover(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var registry = new JobRegistry();
        registry.Add(typeof(QueuedListenerJob), typeof(SendNotificationJob));
        foreach (var type in assemblies.SelectMany(assembly => assembly.GetTypes()).Where(Concrete))
            AddDiscovered(registry, type);
        return registry;
    }

    private static void AddDiscovered(JobRegistry registry, Type type)
    {
        if (typeof(Job).IsAssignableFrom(type) || typeof(Notification).IsAssignableFrom(type))
            registry.Add(type);
        foreach (var handled in ListenerTypes.EventsOf(type))
            registry.Add(type, handled);
    }

    private static bool Concrete(Type type) => type is { IsAbstract: false, IsGenericTypeDefinition: false, IsClass: true };
}

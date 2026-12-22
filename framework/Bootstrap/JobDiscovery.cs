using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Framework.Mail;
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
        registry.Add(typeof(QueuedListenerJob), typeof(SendEmailJob), typeof(SendNotificationJob), typeof(BroadcastEventJob));
        var candidates = assemblies.SelectMany(assembly => assembly.GetTypes()).Where(Concrete).ToArray();
        foreach (var type in candidates)
            AddDiscovered(registry, type);

        var contracts = candidates.Where(HasShouldQueue)
            .SelectMany(ListenerTypes.EventsOf).Where(type => !type.IsSealed).Distinct().ToArray();
        foreach (var candidate in candidates.Where(type => contracts.Any(contract => contract.IsAssignableFrom(type))))
            registry.Add(candidate);
        return registry;
    }

    private static void AddDiscovered(JobRegistry registry, Type type)
    {
        if (typeof(Job).IsAssignableFrom(type)
            || typeof(Notification).IsAssignableFrom(type)
            || typeof(IShouldBroadcast).IsAssignableFrom(type))
            registry.Add(type);
        foreach (var handled in ListenerTypes.EventsOf(type))
            registry.Add(type, handled);
    }

    private static bool HasShouldQueue(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.IsDefined(typeof(ShouldQueueAttribute), inherit: true))
                return true;
        }
        return false;
    }

    private static bool Concrete(Type type) =>
        type is { IsAbstract: false, IsGenericTypeDefinition: false, IsEnum: false } and ({ IsClass: true } or { IsValueType: true });
}

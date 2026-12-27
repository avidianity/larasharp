using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Events.Commands;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Events;

/// <summary>Registers discovered listeners and their dispatcher in each request or job scope.</summary>
public sealed class EventServiceProvider : IServiceProviderModule, ICommandProvider
{
    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(EventListCommand)];

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource(EventTelemetry.SourceName);
        var registration = services.LastOrDefault(service => service.ServiceType == typeof(JobRegistry) && !service.IsKeyedService);
        if (registration?.ImplementationInstance is not JobRegistry registry)
            throw new InvalidOperationException("Register the discovered JobRegistry instance before registering events.");

        foreach (var listener in registry.Types.Where(type => ListenerTypes.EventsOf(type).Any()))
            services.TryAddScoped(listener);
        services.TryAddSingleton<RuntimeListeners>();
        services.TryAddScoped<DispatchScope>();
        services.AddScoped(provider => new EventDispatcher(
            provider.GetRequiredService<QueueManager>(),
            provider.GetServices<IEventDispatchInterceptor>(),
            provider.GetRequiredService<RuntimeListeners>()));
        services.TryAddScoped<IEventDispatcher>(provider => provider.GetRequiredService<EventDispatcher>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ICommandObserver, CommandEvents>());
    }
}

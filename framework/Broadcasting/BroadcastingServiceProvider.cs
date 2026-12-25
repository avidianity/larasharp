using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Registers broadcast drivers, channel registry, built-in WebSocket hub, and the event-to-broadcast bridge.</summary>
public sealed class BroadcastingServiceProvider(Action<IBroadcastChannelRegistry>? configureChannels) : IServiceProviderModule
{
    public BroadcastingServiceProvider()
        : this(null)
    {
    }

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IBroadcastChannelRegistry, BroadcastChannelRegistry>();
        services.TryAddSingleton(provider => new BroadcastWebSocketHub(
            provider.GetRequiredService<ApplicationOptions>().Broadcast.WebSocket,
            provider.GetService<IBroadcastBackplane>(),
            provider.GetService<TimeProvider>(),
            provider.GetService<ILogger<BroadcastWebSocketHub>>(),
            BroadcastPresenceProtocol.MaxSnapshotPartBytes,
            isolationScope: provider.GetService<IIsolationScope>(),
            scopeStates: provider.GetService<IScopeStates>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, BroadcastBackplaneHostedService>());

        services.TryAddKeyedSingleton<IBroadcastDriver>("null", static (_, _) => new NullBroadcastDriver());
        services.TryAddKeyedSingleton<IBroadcastDriver>("log", static (provider, _) =>
            new LogBroadcastDriver(provider.GetRequiredService<IServiceScopeFactory>(), provider.GetService<IBroadcastEncrypter>()));
        services.TryAddKeyedSingleton<IBroadcastDriver>("array", static (provider, _) =>
            new ArrayBroadcastDriver(provider.GetService<IBroadcastEncrypter>()));
        services.TryAddKeyedSingleton<IBroadcastDriver>("websocket", static (provider, _) =>
        {
            var broadcast = provider.GetRequiredService<ApplicationOptions>().Broadcast;
            return new WebSocketBroadcastDriver(
                provider.GetRequiredService<BroadcastWebSocketHub>(),
                broadcast.WebSocket,
                broadcast.EncryptionMasterKey,
                provider.GetService<IIsolationScope>(),
                provider.GetService<IBroadcastEncrypter>());
        });

        services.TryAddSingleton(static provider =>
        {
            var name = provider.GetRequiredService<ApplicationOptions>().Broadcast.Default;
            return provider.GetKeyedService<IBroadcastDriver>(name) ?? throw BroadcastDriverPackages.Missing(name, isDefault: true);
        });
        services.TryAddSingleton<IBroadcaster>(provider => new BroadcastManager(
            provider,
            provider.GetRequiredService<IBroadcastChannelRegistry>(),
            provider.GetRequiredService<ApplicationOptions>().Broadcast.Default));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IEventDispatchInterceptor, BroadcastEventBridge>());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();
        _ = services.GetRequiredService<IBroadcastDriver>();
        configureChannels?.Invoke(services.GetRequiredService<IBroadcastChannelRegistry>());
        return Task.CompletedTask;
    }
}

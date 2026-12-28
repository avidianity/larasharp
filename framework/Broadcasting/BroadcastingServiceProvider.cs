using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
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
        services.AddSingleton<ServerCheck>(CheckServers);
        services.AddTelemetrySource(BroadcastingTelemetry.SourceName);
        services.AddDriverSetting<IBroadcastDriver>("BROADCAST_CONNECTION");
        services.AddSettings<BroadcastOptions>();

        services.TryAddSingleton<IBroadcastChannelRegistry, BroadcastChannelRegistry>();
        services.TryAddSingleton(provider => new BroadcastWebSocketHub(
            provider.GetRequiredService<BroadcastOptions>().WebSocket,
            provider.GetService<IBroadcastBackplane>(),
            provider.GetService<TimeProvider>(),
            provider.GetService<ILogger<BroadcastWebSocketHub>>(),
            BroadcastPresenceProtocol.MaxSnapshotPartBytes,
            isolationScope: provider.GetService<IIsolationScope>(),
            scopeStates: provider.GetService<IScopeStates>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, BroadcastBackplaneHostedService>());

        services.TryAddKeyedSingleton<IBroadcastDriver>("null", static (_, _) => new NullBroadcastDriver());
        services.TryAddKeyedSingleton<IBroadcastDriver>("log", static (provider, _) =>
            new LogBroadcastDriver(provider.GetRequiredService<IServiceScopeFactory>()));
        services.TryAddKeyedSingleton<IBroadcastDriver>("array", static (_, _) => new ArrayBroadcastDriver());
        services.TryAddKeyedSingleton<IBroadcastDriver>("websocket", static (provider, _) =>
        {
            var broadcast = provider.GetRequiredService<BroadcastOptions>();
            return new WebSocketBroadcastDriver(
                provider.GetRequiredService<BroadcastWebSocketHub>(),
                broadcast.WebSocket,
                broadcast.EncryptionMasterKey,
                provider.GetService<IIsolationScope>());
        });

        services.TryAddSingleton(static provider =>
        {
            var name = provider.GetRequiredService<BroadcastOptions>().Default;
            provider.CheckDriver<IBroadcastDriver>("BROADCAST_CONNECTION", name);
            return provider.GetRequiredKeyedService<IBroadcastDriver>(name);
        });
        services.TryAddSingleton<IBroadcaster>(provider => new BroadcastManager(
            provider,
            provider.GetRequiredService<IBroadcastChannelRegistry>(),
            provider.GetRequiredService<BroadcastOptions>().Default));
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

    private static void CheckServers(IServiceProvider services, ServerIssues issues)
    {
        issues.Check("BROADCAST_CONNECTION", services.GetService<IBroadcastDriver>());
    }
}

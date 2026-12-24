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
    private const string PusherClientKey = "broadcast.pusher";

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

        RegisterHttpClient(services);

        services.TryAddKeyedSingleton<IBroadcastDriver>("null", static (_, _) => new NullBroadcastDriver());
        services.TryAddKeyedSingleton<IBroadcastDriver>("log", static (provider, _) =>
            new LogBroadcastDriver(provider.GetRequiredService<IServiceScopeFactory>()));
        services.TryAddKeyedSingleton<IBroadcastDriver>("array", static (_, _) => new ArrayBroadcastDriver());
        services.TryAddKeyedSingleton<IBroadcastDriver>("pusher", static (provider, _) =>
            CreatePusherDriver(provider, "pusher", "PUSHER_APP_ID"));
        services.TryAddKeyedSingleton<IBroadcastDriver>("reverb", static (provider, _) =>
            CreatePusherDriver(provider, "reverb", "REVERB_APP_ID"));
        services.TryAddKeyedSingleton<IBroadcastDriver>("websocket", static (provider, _) =>
        {
            var broadcast = provider.GetRequiredService<ApplicationOptions>().Broadcast;
            return new WebSocketBroadcastDriver(
                provider.GetRequiredService<BroadcastWebSocketHub>(),
                broadcast.WebSocket,
                broadcast.EncryptionMasterKey,
                provider.GetService<IIsolationScope>());
        });

        services.TryAddSingleton(provider => provider.GetRequiredKeyedService<IBroadcastDriver>(
            provider.GetRequiredService<ApplicationOptions>().Broadcast.Default));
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

    private static PusherBroadcastDriver CreatePusherDriver(IServiceProvider provider, string name, string missingSetting)
    {
        var broadcast = provider.GetRequiredService<ApplicationOptions>().Broadcast;
        var pusher = broadcast.Pusher ?? throw new InvalidOperationException(missingSetting);
        return new PusherBroadcastDriver(
            provider.GetRequiredKeyedService<HttpClient>(PusherClientKey),
            pusher,
            provider.GetService<TimeProvider>(),
            name,
            broadcast.EncryptionMasterKey,
            provider.GetService<IIsolationScope>());
    }

    private static void RegisterHttpClient(IServiceCollection services)
    {
        services.TryAddKeyedSingleton<SocketsHttpHandler>(PusherClientKey, static (_, _) => new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        });
        services.TryAddKeyedSingleton<HttpClient>(PusherClientKey, static (provider, _) =>
            new HttpClient(provider.GetRequiredKeyedService<SocketsHttpHandler>(PusherClientKey), disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(10),
            });
    }
}

using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Registers the <c>pusher</c> and <c>reverb</c> broadcast drivers, and the encryption that they use.</summary>
public sealed class PusherBroadcastingServiceProvider : IServiceProviderModule
{
    private const string ClientKey = "broadcast.pusher";

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        new EncryptionBroadcastingServiceProvider().Register(services);

        services.TryAddKeyedSingleton<SocketsHttpHandler>(ClientKey, static (_, _) => new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        });
        services.TryAddKeyedSingleton<HttpClient>(ClientKey, static (provider, _) =>
            new HttpClient(provider.GetRequiredKeyedService<SocketsHttpHandler>(ClientKey), disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(10),
            });
        services.TryAddKeyedSingleton<IBroadcastDriver>("pusher", static (provider, _) =>
            CreateDriver(provider, "pusher", "PUSHER_APP_ID"));
        services.TryAddKeyedSingleton<IBroadcastDriver>("reverb", static (provider, _) =>
            CreateDriver(provider, "reverb", "REVERB_APP_ID"));
    }

    private static PusherBroadcastDriver CreateDriver(IServiceProvider provider, string name, string missingSetting)
    {
        var broadcast = provider.GetRequiredService<ApplicationOptions>().Broadcast;
        return new PusherBroadcastDriver(
            provider.GetRequiredKeyedService<HttpClient>(ClientKey),
            broadcast.Pusher ?? throw new InvalidOperationException(missingSetting),
            provider.GetService<TimeProvider>(),
            name,
            broadcast.EncryptionMasterKey,
            provider.GetService<IIsolationScope>(),
            provider.GetRequiredService<IBroadcastEncrypter>());
    }
}

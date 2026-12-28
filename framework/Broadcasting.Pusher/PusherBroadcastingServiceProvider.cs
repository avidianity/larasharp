using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Broadcasting.PusherBroadcastingServiceProvider>]

namespace Larasharp.Framework.Broadcasting;

/// <summary>Registers the <c>pusher</c> and <c>reverb</c> broadcast drivers.</summary>
public sealed class PusherBroadcastingServiceProvider : IServiceProviderModule
{
    private const string ClientKey = "broadcast.pusher";

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<PusherBroadcastSettings>();
        if (!services.Any(static service => service.ServiceType == typeof(IBroadcastEncrypter)))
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
            CreateDriver(provider, "pusher", provider.GetRequiredService<PusherBroadcastSettings>().Pusher, "PUSHER_APP_ID"));
        services.TryAddKeyedSingleton<IBroadcastDriver>("reverb", static (provider, _) =>
            CreateDriver(provider, "reverb", provider.GetRequiredService<PusherBroadcastSettings>().Reverb, "REVERB_APP_ID"));
    }

    private static PusherBroadcastDriver CreateDriver(
        IServiceProvider provider,
        string name,
        PusherBroadcastOptions? options,
        string missingSetting)
    {
        var masterKey = provider.GetService<BroadcastOptions>()?.EncryptionMasterKey;
        return new PusherBroadcastDriver(
            provider.GetRequiredKeyedService<HttpClient>(ClientKey),
            options ?? throw new InvalidOperationException(missingSetting),
            provider.GetService<TimeProvider>(),
            name,
            masterKey,
            provider.GetService<IIsolationScope>());
    }
}

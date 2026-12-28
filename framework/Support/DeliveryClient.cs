using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Support;

/// <summary>Registers HTTP clients for outbound deliveries.</summary>
public static class DeliveryClient
{
    /// <summary>Creates a named client without cookies or redirects.</summary>
    public static void Register(IServiceCollection services, string name)
    {
        services.TryAddKeyedSingleton<SocketsHttpHandler>(name, (_, _) => new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        });
        services.TryAddKeyedSingleton<HttpClient>(name, (provider, _) =>
            new HttpClient(provider.GetRequiredKeyedService<SocketsHttpHandler>(name), disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(10),
            });
    }
}

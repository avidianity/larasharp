using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Authentication;

/// <summary>Registers JWT options, token service, and the JWT authentication guard driver.</summary>
public sealed class JwtAuthenticationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource(JwtTelemetry.SourceName);

        services.AddSettings<JwtOptions>();
        services.TryAddSingleton<JwtOptions>();
        if (services.HasSettings() && services.Settings<JwtOptions>().SigningKey is not null)
        {
            services.AddSettings<AuthOptions>();
            if (services.Settings<AuthOptions>().Guard is null)
                services.Replace(ServiceDescriptor.Singleton(new AuthOptions(JwtAuthGuard.GuardName)));
        }
        services.TryAddSingleton<IJwtTokenService>(provider => new JwtTokenService(
            provider.GetRequiredService<JwtOptions>(),
            provider.GetService<TimeProvider>(),
            provider.GetService<IIsolationScope>())
        {
            RevocationPlace = provider.GetService<JwtRevocationPlace>()?.Name,
        });
        services.AddTransient<IScopeTokenReader, JwtScopeReader>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthGuard, JwtAuthGuard>(static provider => new JwtAuthGuard(
            provider.GetRequiredService<IJwtTokenService>(),
            provider.GetRequiredService<ITokenRevocationStore>(),
            provider.GetRequiredService<JwtOptions>(),
            provider.GetService<TimeProvider>(),
            provider.GetService<IAuthUserProvider>(),
            provider.GetService<IHashManager>(),
            provider.GetService<IIsolationScope>(),
            provider.GetService<ILogger<JwtAuthGuard>>())
        {
            RevocationPlace = provider.GetService<JwtRevocationPlace>()?.Name,
        }));
    }
}

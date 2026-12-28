using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Authentication.JwtAuthenticationServiceProvider>]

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
        if (services.HasSettings())
        {
            services.AddSettings<AuthOptions>();
            services.Replace(ServiceDescriptor.Singleton<AuthOptions>(static provider =>
            {
                var auth = provider.RequireStore().Get<AuthOptions>();
                return auth.Guard is null && provider.GetRequiredService<JwtOptions>().SigningKey is not null
                    ? new AuthOptions(JwtAuthGuard.GuardName) : auth;
            }));
        }

        services.TryAddSingleton<IJwtTokenService>(provider => new JwtTokenService(
            provider.GetRequiredService<JwtOptions>(),
            provider.GetService<TimeProvider>(),
            provider.GetService<IIsolationScope>())
        {
            RevocationPlace = provider.GetService<JwtRevocationPlace>()?.Name,
        });
        services.AddTransient<IScopeTokenReader, JwtScopeReader>();
        services.AddDriverName<IAuthGuard>(JwtAuthGuard.GuardName);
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

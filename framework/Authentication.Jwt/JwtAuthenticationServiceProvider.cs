using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Authentication;

/// <summary>Registers JWT options, token service, and the JWT authentication guard driver.</summary>
public sealed class JwtAuthenticationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(ResolveOptions);
        services.TryAddSingleton<IJwtTokenService>(provider => new JwtTokenService(
            provider.GetRequiredService<JwtOptions>(),
            provider.GetService<TimeProvider>(),
            provider.GetService<IIsolationScope>()));
        services.AddTransient<IScopeTokenReader, JwtScopeReader>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthGuard, JwtAuthGuard>());
    }

    private static JwtOptions ResolveOptions(IServiceProvider provider)
    {
        if (provider.GetService<ApplicationOptions>() is { } appOptions)
            return JwtOptionsLoader.Load(appOptions);
        if (provider.GetService<IConfigRepository>() is { } config)
            return JwtOptionsLoader.Load(config);
        return new JwtOptions();
    }
}

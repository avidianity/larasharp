using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Authentication;

/// <summary>Registers core driver-agnostic authentication services, revocation storage, and the AccessActor bridge.</summary>
public sealed class AuthenticationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddHttpContextAccessor();
        services.TryAddSingleton<AuthGuardRegistry>();
        services.TryAddSingleton(provider =>
            provider.GetService<ApplicationOptions>()?.Auth ?? ResolveDefaultOptions(provider));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthGuard, NullAuthGuard>());
        services.TryAddSingleton<ITokenRevocationStore>(provider =>
            provider.GetService<CacheStore>() is { } cache
                ? new CacheTokenRevocationStore(cache)
                : new NullTokenRevocationStore());
        services.TryAddScoped<IAuthManager>(provider => new AuthManager(
            provider.GetRequiredService<AuthOptions>().Default,
            provider.GetServices<IAuthGuard>(),
            provider.GetRequiredService<AuthGuardRegistry>(),
            provider,
            provider.GetService<IEventDispatcher>()));
        services.TryAddScoped<AccessActor>(provider => PrincipalFactory.ToAccessActor(
            provider.GetService<IAuthManager>()?.User
            ?? provider.GetService<IHttpContextAccessor>()?.HttpContext?.User));
    }

    private static AuthOptions ResolveDefaultOptions(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var nonNullGuards = scope.ServiceProvider.GetServices<IAuthGuard>()
            .Where(guard => !string.Equals(guard.Name, NullAuthGuard.GuardName, StringComparison.OrdinalIgnoreCase))
            .Select(guard => guard.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return nonNullGuards.Length == 1
            ? new AuthOptions(nonNullGuards[0])
            : new AuthOptions(NullAuthGuard.GuardName);
    }
}

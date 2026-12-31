using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.Claims;

namespace Larasharp.Framework.Authentication;

/// <summary>Registers core driver-agnostic authentication services, revocation storage, and the AccessActor bridge.</summary>
public sealed class AuthenticationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ServerCheck>(CheckServers);
        services.AddTelemetrySource(AuthenticationTelemetry.SourceName);

        services.AddHttpContextAccessor();
        services.TryAddSingleton<AuthGuardRegistry>();
        services.AddDriverSetting<IAuthGuard>("AUTH_GUARD", static guard => guard.Name);
        services.AddSettings<AuthOptions>();
        services.TryAddSingleton(ResolveDefaultOptions);
        services.AddDriverName<IAuthGuard>(NullAuthGuard.GuardName);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthGuard, NullAuthGuard>());
        services.TryAddScoped<ITokenRevocationStore>(provider =>
            provider.GetService<CacheStore>() is { } cache
                ? new CacheTokenRevocationStore(cache)
                : new NullTokenRevocationStore());
        services.TryAddScoped<IAuthManager>(provider => new AuthManager(
            provider.GetRequiredService<AuthOptions>().Guard ?? NullAuthGuard.GuardName,
            provider.GetServices<IAuthGuard>(),
            provider.GetRequiredService<AuthGuardRegistry>(),
            provider,
            provider.GetService<IEventDispatcher>()));
        services.TryAddScoped<IAccessActorResolver>(provider => new AuthAccessActorResolver(
            provider.GetService<IAuthManager>(),
            provider.GetService<IHttpContextAccessor>()));
        services.TryAddTransient<AccessActor>(provider =>
            provider.GetRequiredService<IAccessActorResolver>().Resolve());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();

        using var scope = services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthManager>();
        _ = auth.Guard();
        return Task.CompletedTask;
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

    private sealed class AuthAccessActorResolver(
        IAuthManager? auth,
        IHttpContextAccessor? httpContextAccessor) : IAccessActorResolver
    {
        public AccessActor Resolve() => PrincipalFactory.ToAccessActor(
            auth?.User ?? RequestUser(httpContextAccessor?.HttpContext));

        /// <summary>The user signed in to the isolation scope of the request, so work of another scope does not act as that user.</summary>
        private static ClaimsPrincipal? RequestUser(HttpContext? context) =>
            context is not null && Equals(context.Items[IsolationFlow.RequestItem], IsolationFlow.Current) ? context.User : null;
    }

    private static void CheckServers(IServiceProvider services, ServerIssues issues)
    {
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        if (provider.GetService<IAuthManager>() is { } auth)
        {
            var guard = auth.Guard();
            issues.Check("AUTH_GUARD", guard);
            if (string.Equals(guard.Name, "jwt", StringComparison.OrdinalIgnoreCase)
                && provider.GetService<ITokenRevocationStore>() is NullTokenRevocationStore)
            {
                issues.Add(
                    "ITokenRevocationStore",
                    "NullTokenRevocationStore does not record or enforce token revocations.",
                    "Register CacheServiceProvider or a persistent ITokenRevocationStore when using the jwt guard.");
            }
        }
        issues.Check("IAuthUserProvider", provider.GetService<IAuthUserProvider>());
    }
}

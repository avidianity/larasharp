using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Authorization;

/// <summary>Service registration helpers for abilities, resource policies, and global gate hooks.</summary>
public static class AuthorizationExtensions
{
    public static IServiceCollection AddGateAbility<TAbility>(this IServiceCollection services, string ability)
        where TAbility : class, IGateAbility =>
        RegisterKeyed<IGateAbility, TAbility>(services, ability);

    public static IServiceCollection AddGateAbility(
        this IServiceCollection services,
        string ability,
        Func<AccessActor, CancellationToken, ValueTask<AuthorizationResponse>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RegisterKeyed<IGateAbility>(services, ability, new DelegateAbility(handler));
    }

    public static IServiceCollection AddPolicy<TResource, TPolicy>(this IServiceCollection services, string ability)
        where TPolicy : class, IPolicy<TResource> =>
        RegisterKeyed<IPolicy<TResource>, TPolicy>(services, ability);

    public static IServiceCollection AddPolicy<TResource>(
        this IServiceCollection services,
        string ability,
        Func<AccessActor, TResource, bool> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RegisterKeyed<IPolicy<TResource>>(services, ability, new DelegatePolicy<TResource>(handler));
    }

    public static IServiceCollection AddAsyncPolicy<TResource, TPolicy>(this IServiceCollection services, string ability)
        where TPolicy : class, IAsyncPolicy<TResource> =>
        RegisterKeyed<IAsyncPolicy<TResource>, TPolicy>(services, ability);

    public static IServiceCollection AddAsyncPolicy<TResource>(
        this IServiceCollection services,
        string ability,
        Func<AccessActor, TResource, CancellationToken, ValueTask<AuthorizationResponse>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RegisterKeyed<IAsyncPolicy<TResource>>(services, ability, new DelegateAsyncPolicy<TResource>(handler));
    }

    public static IServiceCollection AddGateHook<THook>(this IServiceCollection services)
        where THook : class, IGateHook
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IGateHook, THook>();
        return services;
    }

    public static IServiceCollection AddGateBefore(
        this IServiceCollection services,
        Func<AccessActor, string, object?, CancellationToken, ValueTask<AuthorizationResponse?>> handler)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(handler);
        services.AddSingleton<IGateHook>(new DelegateHook(before: handler));
        return services;
    }

    public static IServiceCollection AddGateAfter(
        this IServiceCollection services,
        Func<AccessActor, string, object?, AuthorizationResponse, CancellationToken, ValueTask<AuthorizationResponse?>> handler)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(handler);
        services.AddSingleton<IGateHook>(new DelegateHook(after: handler));
        return services;
    }

    private static IServiceCollection RegisterKeyed<TService, TImplementation>(IServiceCollection services, string ability)
        where TService : class
        where TImplementation : class, TService
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        services.AddKeyedSingleton<TService, TImplementation>(ability);
        return services;
    }

    private static IServiceCollection RegisterKeyed<TService>(IServiceCollection services, string ability, TService instance)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        services.AddKeyedSingleton(ability, instance);
        return services;
    }

    private sealed class DelegateAbility(Func<AccessActor, CancellationToken, ValueTask<AuthorizationResponse>> handler) : IGateAbility
    {
        public ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            handler(actor, cancellationToken);
    }

    private sealed class DelegatePolicy<TResource>(Func<AccessActor, TResource, bool> handler) : IPolicy<TResource>
    {
        public bool Allows(AccessActor actor, TResource resource) => handler(actor, resource);
    }

    private sealed class DelegateAsyncPolicy<TResource>(
        Func<AccessActor, TResource, CancellationToken, ValueTask<AuthorizationResponse>> handler) : IAsyncPolicy<TResource>
    {
        public ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, TResource resource, CancellationToken cancellationToken = default) =>
            handler(actor, resource, cancellationToken);
    }

    private sealed class DelegateHook(
        Func<AccessActor, string, object?, CancellationToken, ValueTask<AuthorizationResponse?>>? before = null,
        Func<AccessActor, string, object?, AuthorizationResponse, CancellationToken, ValueTask<AuthorizationResponse?>>? after = null) : IGateHook
    {
        public ValueTask<AuthorizationResponse?> BeforeAsync(AccessActor actor, string ability, object? resource, CancellationToken cancellationToken = default) =>
            before is null ? ValueTask.FromResult<AuthorizationResponse?>(null) : before(actor, ability, resource, cancellationToken);

        public ValueTask<AuthorizationResponse?> AfterAsync(AccessActor actor, string ability, object? resource, AuthorizationResponse response, CancellationToken cancellationToken = default) =>
            after is null ? ValueTask.FromResult<AuthorizationResponse?>(null) : after(actor, ability, resource, response, cancellationToken);
    }
}

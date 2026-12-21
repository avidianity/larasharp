using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Authorization;

/// <summary>Service registration helpers for abilities, resource policies, global gate hooks, and authorization options.</summary>
public static class AuthorizationExtensions
{
    public static IServiceCollection ConfigureAuthorization(this IServiceCollection services, Action<AuthorizationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(AuthorizationOptions))?.ImplementationInstance as AuthorizationOptions;
        var options = existing ?? new AuthorizationOptions();
        configure(options);
        if (existing is null)
            services.AddSingleton(options);
        return services;
    }

    public static IServiceCollection AddGateAbility<TAbility>(this IServiceCollection services, string ability)
        where TAbility : class, IGateAbility =>
        RegisterKeyedScoped<IGateAbility, TAbility>(services, ability);

    public static IServiceCollection AddGateAbility(
        this IServiceCollection services,
        string ability,
        Func<AccessActor, CancellationToken, ValueTask<AuthorizationResponse>> handler,
        bool allowGuests = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RegisterKeyedSingleton<IGateAbility>(services, ability, new DelegateAbility(handler, allowGuests));
    }

    public static IServiceCollection AddPolicy<TResource, TPolicy>(this IServiceCollection services, string ability)
        where TPolicy : class, IPolicy<TResource> =>
        RegisterKeyedScoped<IPolicy<TResource>, TPolicy>(services, ability);

    public static IServiceCollection AddPolicy<TResource>(
        this IServiceCollection services,
        string ability,
        Func<AccessActor, TResource, bool> handler,
        bool allowGuests = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RegisterKeyedSingleton<IPolicy<TResource>>(services, ability, new DelegatePolicy<TResource>(handler, allowGuests));
    }

    public static IServiceCollection AddAsyncPolicy<TResource, TPolicy>(this IServiceCollection services, string ability)
        where TPolicy : class, IAsyncPolicy<TResource> =>
        RegisterKeyedScoped<IAsyncPolicy<TResource>, TPolicy>(services, ability);

    public static IServiceCollection AddAsyncPolicy<TResource>(
        this IServiceCollection services,
        string ability,
        Func<AccessActor, TResource, CancellationToken, ValueTask<AuthorizationResponse>> handler,
        bool allowGuests = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RegisterKeyedSingleton<IAsyncPolicy<TResource>>(services, ability, new DelegateAsyncPolicy<TResource>(handler, allowGuests));
    }

    public static IServiceCollection AddResourcePolicy<TResource, TPolicy>(this IServiceCollection services)
        where TResource : notnull
        where TPolicy : class, IResourcePolicy<TResource>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IResourcePolicy<TResource>, TPolicy>();
        return services;
    }

    public static IServiceCollection AddGateHook<THook>(this IServiceCollection services)
        where THook : class, IGateHook
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IGateHook, THook>();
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

    private static IServiceCollection RegisterKeyedScoped<TService, TImplementation>(IServiceCollection services, string ability)
        where TService : class
        where TImplementation : class, TService
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        services.AddKeyedScoped<TService, TImplementation>(ability);
        return services;
    }

    private static IServiceCollection RegisterKeyedSingleton<TService>(IServiceCollection services, string ability, TService instance)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        services.AddKeyedSingleton(ability, instance);
        return services;
    }

    private sealed class DelegateAbility(Func<AccessActor, CancellationToken, ValueTask<AuthorizationResponse>> handler, bool allowGuests) : IGateAbility
    {
        public bool AllowsGuests => allowGuests;

        public ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
            handler(actor, cancellationToken);
    }

    private sealed class DelegatePolicy<TResource>(Func<AccessActor, TResource, bool> handler, bool allowGuests) : IPolicy<TResource>
    {
        public bool AllowsGuests => allowGuests;

        public bool Allows(AccessActor actor, TResource resource) => handler(actor, resource);
    }

    private sealed class DelegateAsyncPolicy<TResource>(
        Func<AccessActor, TResource, CancellationToken, ValueTask<AuthorizationResponse>> handler,
        bool allowGuests) : IAsyncPolicy<TResource>
    {
        public bool AllowsGuests => allowGuests;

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

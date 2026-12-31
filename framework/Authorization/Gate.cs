using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Authorization;

/// <summary>Evaluates abilities, keyed and cohesive resource policies, guests, optional grants, inline checks, and global hooks.</summary>
public sealed class Gate : IGate
{
    private readonly Func<AccessActor> actorResolver;
    private readonly IServiceProvider services;
    private readonly IGrants? grants;
    private readonly AuthorizationResponse defaultDenial;

    public Gate(AccessActor? actor, IServiceProvider services, IGrants? grants = null)
        : this(CreateStaticResolver(actor), services, grants)
    {
    }

    public Gate(Func<AccessActor?> actorResolver, IServiceProvider services, IGrants? grants = null)
    {
        ArgumentNullException.ThrowIfNull(actorResolver);
        ArgumentNullException.ThrowIfNull(services);
        this.actorResolver = () => actorResolver() ?? GuestActor.Instance;
        this.services = services;
        this.grants = grants ?? services.GetService<IGrants>();
        defaultDenial = services.GetService<AuthorizationOptions>()?.DefaultDenialResponse ?? AuthorizationResponse.Deny();
    }

    public AccessActor Actor => actorResolver();

    public IGate ForActor(AccessActor? actor) => new Gate(actor, services, grants);

    public ValueTask<AuthorizationResponse> InspectAsync(string ability, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        return EvaluateAsync(ability, resource: null, currentActor => EvaluateAbilityAsync(currentActor, ability, cancellationToken), cancellationToken);
    }

    public ValueTask<AuthorizationResponse> InspectAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        ArgumentNullException.ThrowIfNull(resource);
        return EvaluateAsync(ability, resource, currentActor => EvaluateResourceAsync(currentActor, ability, resource, cancellationToken), cancellationToken);
    }

    public ValueTask<AuthorizationResponse> InspectAsync<T>(string ability, CancellationToken cancellationToken = default)
        where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        return EvaluateAsync(ability, resource: typeof(T), currentActor => EvaluateResourceTypeAsync<T>(currentActor, ability, cancellationToken), cancellationToken);
    }

    public async ValueTask<bool> AllowsAsync(string ability, CancellationToken cancellationToken = default) =>
        (await InspectAsync(ability, cancellationToken).ConfigureAwait(false)).Allowed;

    public async ValueTask<bool> AllowsAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync(ability, resource, cancellationToken).ConfigureAwait(false)).Allowed;

    public async ValueTask<bool> AllowsAsync<T>(string ability, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync<T>(ability, cancellationToken).ConfigureAwait(false)).Allowed;

    public async ValueTask<bool> DeniesAsync(string ability, CancellationToken cancellationToken = default) =>
        (await InspectAsync(ability, cancellationToken).ConfigureAwait(false)).Denied;

    public async ValueTask<bool> DeniesAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync(ability, resource, cancellationToken).ConfigureAwait(false)).Denied;

    public async ValueTask<bool> DeniesAsync<T>(string ability, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync<T>(ability, cancellationToken).ConfigureAwait(false)).Denied;

    public ValueTask<bool> AnyAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default) =>
        MatchAbilitiesAsync(abilities, ability => AllowsAsync(ability, cancellationToken), requireAll: false);

    public ValueTask<bool> AnyAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(resource);
        return MatchAbilitiesAsync(abilities, ability => AllowsAsync(ability, resource, cancellationToken), requireAll: false);
    }

    public ValueTask<bool> AnyAsync<T>(IEnumerable<string> abilities, CancellationToken cancellationToken = default)
        where T : notnull =>
        MatchAbilitiesAsync(abilities, ability => AllowsAsync<T>(ability, cancellationToken), requireAll: false);

    public async ValueTask<bool> NoneAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default) =>
        !await AnyAsync(abilities, cancellationToken).ConfigureAwait(false);

    public async ValueTask<bool> NoneAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        !await AnyAsync(abilities, resource, cancellationToken).ConfigureAwait(false);

    public async ValueTask<bool> NoneAsync<T>(IEnumerable<string> abilities, CancellationToken cancellationToken = default)
        where T : notnull =>
        !await AnyAsync<T>(abilities, cancellationToken).ConfigureAwait(false);

    public ValueTask<bool> CheckAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default) =>
        MatchAbilitiesAsync(abilities, ability => AllowsAsync(ability, cancellationToken), requireAll: true);

    public ValueTask<bool> CheckAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(resource);
        return MatchAbilitiesAsync(abilities, ability => AllowsAsync(ability, resource, cancellationToken), requireAll: true);
    }

    public ValueTask<bool> CheckAsync<T>(IEnumerable<string> abilities, CancellationToken cancellationToken = default)
        where T : notnull =>
        MatchAbilitiesAsync(abilities, ability => AllowsAsync<T>(ability, cancellationToken), requireAll: true);

    public async ValueTask<AuthorizationResponse> AuthorizeAsync(string ability, CancellationToken cancellationToken = default) =>
        (await InspectAsync(ability, cancellationToken).ConfigureAwait(false)).Authorize();

    public async ValueTask<AuthorizationResponse> AuthorizeAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync(ability, resource, cancellationToken).ConfigureAwait(false)).Authorize();

    public async ValueTask<AuthorizationResponse> AuthorizeAsync<T>(string ability, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync<T>(ability, cancellationToken).ConfigureAwait(false)).Authorize();

    public AuthorizationResponse AllowIf(bool condition, string? message = null, string? code = null, int? status = null) =>
        EvaluateInline(condition, message, code, status);

    public ValueTask<AuthorizationResponse> AllowIfAsync(
        Func<AccessActor, CancellationToken, ValueTask<bool>> predicate,
        string? message = null,
        string? code = null,
        int? status = null,
        CancellationToken cancellationToken = default) =>
        EvaluateInlineAsync(predicate, invert: false, message, code, status, cancellationToken);

    public AuthorizationResponse DenyIf(bool condition, string? message = null, string? code = null, int? status = null) =>
        EvaluateInline(!condition, message, code, status);

    public ValueTask<AuthorizationResponse> DenyIfAsync(
        Func<AccessActor, CancellationToken, ValueTask<bool>> predicate,
        string? message = null,
        string? code = null,
        int? status = null,
        CancellationToken cancellationToken = default) =>
        EvaluateInlineAsync(predicate, invert: true, message, code, status, cancellationToken);

    public bool HasAbility(string ability)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        return services.GetKeyedService<IGateAbility>(ability) is not null;
    }

    public bool HasPolicy<T>(string? ability = null)
        where T : notnull =>
        PolicyResolver.HasPolicy<T>(services, ability);

    private AuthorizationResponse EvaluateInline(bool allowed, string? message, string? code, int? status)
    {
        if (allowed)
            return AuthorizationResponse.Allow();

        var response = message is null && code is null && status is null
            ? defaultDenial
            : AuthorizationResponse.Deny(message, code, status);
        return response.Authorize();
    }

    private async ValueTask<AuthorizationResponse> EvaluateInlineAsync(
        Func<AccessActor, CancellationToken, ValueTask<bool>> predicate,
        bool invert,
        string? message,
        string? code,
        int? status,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var outcome = await predicate(Actor, cancellationToken).ConfigureAwait(false);
        return EvaluateInline(invert ? !outcome : outcome, message, code, status);
    }

    private static async ValueTask<bool> MatchAbilitiesAsync(
        IEnumerable<string> abilities,
        Func<string, ValueTask<bool>> check,
        bool requireAll)
    {
        ArgumentNullException.ThrowIfNull(abilities);
        foreach (var ability in abilities)
        {
            var allowed = await check(ability).ConfigureAwait(false);
            if (requireAll ? !allowed : allowed)
                return !requireAll;
        }

        return requireAll;
    }

    private async ValueTask<AuthorizationResponse> EvaluateAsync(
        string ability,
        object? resource,
        Func<AccessActor, ValueTask<AuthorizationResponse>> evaluate,
        CancellationToken cancellationToken)
    {
        var currentActor = Actor;
        var hooks = services.GetServices<IGateHook>().ToArray();
        AuthorizationResponse? decision = null;
        foreach (var hook in hooks)
        {
            decision = await hook.BeforeAsync(currentActor, ability, resource, cancellationToken).ConfigureAwait(false);
            if (decision is not null)
                break;
        }
        decision ??= await evaluate(currentActor).ConfigureAwait(false);
        foreach (var hook in hooks)
        {
            var overrideDecision = await hook.AfterAsync(currentActor, ability, resource, decision, cancellationToken).ConfigureAwait(false);
            if (overrideDecision is not null)
                decision = overrideDecision;
        }
        return decision;
    }

    private async ValueTask<AuthorizationResponse> EvaluateAbilityAsync(
        AccessActor currentActor,
        string ability,
        CancellationToken cancellationToken)
    {
        var handler = services.GetKeyedService<IGateAbility>(ability);
        if (handler is null || !await PassesPreconditionsAsync(currentActor, ability, handler.AllowsGuests, cancellationToken).ConfigureAwait(false))
            return defaultDenial;
        return await handler.AuthorizeAsync(currentActor, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<AuthorizationResponse> EvaluateResourceAsync<T>(
        AccessActor currentActor,
        string ability,
        T resource,
        CancellationToken cancellationToken)
        where T : notnull
    {
        var asyncPolicy = services.GetKeyedService<IAsyncPolicy<T>>(ability);
        if (asyncPolicy is not null)
        {
            return await PassesPreconditionsAsync(currentActor, ability, asyncPolicy.AllowsGuests, cancellationToken).ConfigureAwait(false)
                ? await asyncPolicy.AuthorizeAsync(currentActor, resource, cancellationToken).ConfigureAwait(false)
                : defaultDenial;
        }

        var syncPolicy = services.GetKeyedService<IPolicy<T>>(ability);
        if (syncPolicy is not null)
        {
            return await PassesPreconditionsAsync(currentActor, ability, syncPolicy.AllowsGuests, cancellationToken).ConfigureAwait(false)
                && syncPolicy.Allows(currentActor, resource)
                ? AuthorizationResponse.Allow()
                : defaultDenial;
        }

        return await EvaluateResourcePolicyAsync(currentActor, ability, resource, hasResource: true, cancellationToken).ConfigureAwait(false);
    }

    private ValueTask<AuthorizationResponse> EvaluateResourceTypeAsync<T>(
        AccessActor currentActor,
        string ability,
        CancellationToken cancellationToken)
        where T : notnull =>
        EvaluateResourcePolicyAsync<T>(currentActor, ability, resource: default, hasResource: false, cancellationToken);

    private async ValueTask<AuthorizationResponse> EvaluateResourcePolicyAsync<T>(
        AccessActor currentActor,
        string ability,
        T? resource,
        bool hasResource,
        CancellationToken cancellationToken)
        where T : notnull
    {
        var policy = PolicyResolver.ResolveResourcePolicy<T>(services, out var owned);
        if (policy is null)
            return defaultDenial;

        try
        {
            if (!await PassesPreconditionsAsync(currentActor, ability, policy.AllowsGuests, cancellationToken).ConfigureAwait(false))
                return defaultDenial;

            var before = await policy.BeforeAsync(currentActor, ability, cancellationToken).ConfigureAwait(false);
            if (before is not null)
                return before;

            AuthorizationResponse? response;
            if (policy is ResourcePolicy<T> resourcePolicy)
                response = await resourcePolicy.AuthorizeAsync(currentActor, ability, resource, hasResource, cancellationToken).ConfigureAwait(false);
            else if (!hasResource && typeof(T).IsValueType)
                response = null;
            else
                response = await policy.AuthorizeAsync(currentActor, ability, resource, cancellationToken).ConfigureAwait(false);
            return response ?? defaultDenial;
        }
        finally
        {
            if (owned)
                await DisposePolicyAsync(policy).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> PassesPreconditionsAsync(
        AccessActor currentActor,
        string ability,
        bool allowsGuests,
        CancellationToken cancellationToken)
    {
        if (currentActor.IsGuest && !allowsGuests)
            return false;
        return grants is null || await grants.AllowsAsync(currentActor, ability, cancellationToken).ConfigureAwait(false);
    }

    private static Func<AccessActor?> CreateStaticResolver(AccessActor? actor)
    {
        var resolved = actor ?? GuestActor.Instance;
        return () => resolved;
    }

    private static async ValueTask DisposePolicyAsync(object policy)
    {
        if (policy is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else if (policy is IDisposable disposable)
            disposable.Dispose();
    }
}

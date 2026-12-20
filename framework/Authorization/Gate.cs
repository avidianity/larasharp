using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Authorization;

/// <summary>Evaluates abilities, resource policies, optional grants, and global before/after hooks.</summary>
public sealed class Gate : IGate
{
    private readonly AccessActor actor;
    private readonly IServiceProvider services;
    private readonly IGrants? grants;

    public Gate(AccessActor actor, IServiceProvider services, IGrants? grants = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(services);
        this.actor = actor;
        this.services = services;
        this.grants = grants ?? services.GetService<IGrants>();
    }

    public IGate ForActor(AccessActor actor) => new Gate(actor, services, grants);

    public ValueTask<AuthorizationResponse> InspectAsync(string ability, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        return EvaluateAsync(ability, resource: null, () => EvaluateAbilityAsync(ability, cancellationToken), cancellationToken);
    }

    public ValueTask<AuthorizationResponse> InspectAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        ArgumentNullException.ThrowIfNull(resource);
        return EvaluateAsync(ability, resource, () => EvaluateResourceAsync(ability, resource, cancellationToken), cancellationToken);
    }

    public async ValueTask<bool> AllowsAsync(string ability, CancellationToken cancellationToken = default) =>
        (await InspectAsync(ability, cancellationToken).ConfigureAwait(false)).Allowed;

    public async ValueTask<bool> AllowsAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync(ability, resource, cancellationToken).ConfigureAwait(false)).Allowed;

    public async ValueTask<bool> DeniesAsync(string ability, CancellationToken cancellationToken = default) =>
        (await InspectAsync(ability, cancellationToken).ConfigureAwait(false)).Denied;

    public async ValueTask<bool> DeniesAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync(ability, resource, cancellationToken).ConfigureAwait(false)).Denied;

    public async ValueTask<bool> AnyAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(abilities);
        foreach (var ability in abilities)
        {
            if (await AllowsAsync(ability, cancellationToken).ConfigureAwait(false))
                return true;
        }
        return false;
    }

    public async ValueTask<bool> AnyAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(abilities);
        ArgumentNullException.ThrowIfNull(resource);
        foreach (var ability in abilities)
        {
            if (await AllowsAsync(ability, resource, cancellationToken).ConfigureAwait(false))
                return true;
        }
        return false;
    }

    public async ValueTask<bool> NoneAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default) =>
        !await AnyAsync(abilities, cancellationToken).ConfigureAwait(false);

    public async ValueTask<bool> NoneAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        !await AnyAsync(abilities, resource, cancellationToken).ConfigureAwait(false);

    public async ValueTask<AuthorizationResponse> AuthorizeAsync(string ability, CancellationToken cancellationToken = default) =>
        (await InspectAsync(ability, cancellationToken).ConfigureAwait(false)).Authorize();

    public async ValueTask<AuthorizationResponse> AuthorizeAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        (await InspectAsync(ability, resource, cancellationToken).ConfigureAwait(false)).Authorize();

    private async ValueTask<AuthorizationResponse> EvaluateAsync(
        string ability,
        object? resource,
        Func<ValueTask<AuthorizationResponse>> evaluate,
        CancellationToken cancellationToken)
    {
        var hooks = services.GetServices<IGateHook>().ToArray();
        AuthorizationResponse? decision = null;
        foreach (var hook in hooks)
        {
            decision = await hook.BeforeAsync(actor, ability, resource, cancellationToken).ConfigureAwait(false);
            if (decision is not null)
                break;
        }
        decision ??= await evaluate().ConfigureAwait(false);
        foreach (var hook in hooks)
        {
            var overrideDecision = await hook.AfterAsync(actor, ability, resource, decision, cancellationToken).ConfigureAwait(false);
            if (overrideDecision is not null)
                decision = overrideDecision;
        }
        return decision;
    }

    private async ValueTask<AuthorizationResponse> EvaluateAbilityAsync(string ability, CancellationToken cancellationToken)
    {
        var handler = services.GetKeyedService<IGateAbility>(ability);
        if (handler is null)
            return AuthorizationResponse.Deny();
        if (grants is not null && !await grants.AllowsAsync(actor, ability, cancellationToken).ConfigureAwait(false))
            return AuthorizationResponse.Deny();
        return await handler.AuthorizeAsync(actor, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<AuthorizationResponse> EvaluateResourceAsync<T>(string ability, T resource, CancellationToken cancellationToken)
        where T : notnull
    {
        var asyncPolicy = services.GetKeyedService<IAsyncPolicy<T>>(ability);
        var syncPolicy = asyncPolicy is null ? services.GetKeyedService<IPolicy<T>>(ability) : null;
        if (asyncPolicy is null && syncPolicy is null)
            return AuthorizationResponse.Deny();
        if (grants is not null && !await grants.AllowsAsync(actor, ability, cancellationToken).ConfigureAwait(false))
            return AuthorizationResponse.Deny();
        if (asyncPolicy is not null)
            return await asyncPolicy.AuthorizeAsync(actor, resource, cancellationToken).ConfigureAwait(false);
        return syncPolicy!.Allows(actor, resource) ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny();
    }
}

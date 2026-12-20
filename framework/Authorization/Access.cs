using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Authorization;

public sealed class Access
{
    private readonly AccessActor actor;
    private readonly IGrants grants;
    private readonly IServiceProvider? services;
    private readonly IEnumerable<string>? permissions;

    public Access(AccessActor actor, IGrants grants, IServiceProvider services)
    {
        this.actor = actor ?? throw new ArgumentNullException(nameof(actor));
        this.grants = grants ?? throw new ArgumentNullException(nameof(grants));
        this.services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public ValueTask DemandAsync<T>(string permission, T resource, CancellationToken cancellationToken = default)
        where T : notnull => CheckAsync(permission, resource, services?.GetKeyedService<IPolicy<T>>(permission), cancellationToken);

    private async ValueTask CheckAsync<T>(string permission, T resource, IPolicy<T>? policy, CancellationToken cancellationToken)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (policy is null || !await grants.AllowsAsync(actor, permission, cancellationToken).ConfigureAwait(false)
            || !policy.Allows(actor, resource))
            throw new UnauthorizedAccessException();
    }

    internal Access(AccessActor actor, IGrants grants, IEnumerable<string> permissions)
    {
        this.actor = actor ?? throw new ArgumentNullException(nameof(actor));
        this.grants = grants;
        this.permissions = permissions;
    }

    internal ValueTask DemandAsync<T>(string permission, T resource, IPolicy<T> policy, CancellationToken cancellationToken)
        where T : notnull => CheckAsync(permission, resource,
            permissions?.Contains(permission, StringComparer.Ordinal) == true ? policy : null, cancellationToken);
}

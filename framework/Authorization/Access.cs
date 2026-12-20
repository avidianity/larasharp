using Larasharp.Framework.Authorization.Contracts;
using System.Collections.Frozen;

namespace Larasharp.Framework.Authorization;

public sealed class Access(AccessActor actor, IGrants grants, IEnumerable<string> permissions)
{
    private readonly AccessActor actor = actor ?? throw new ArgumentNullException(nameof(actor));
    private readonly IGrants grants = grants ?? throw new ArgumentNullException(nameof(grants));
    private readonly FrozenSet<string> known = permissions.ToFrozenSet(StringComparer.Ordinal);

    public async ValueTask DemandAsync<T>(string permission, T resource, IPolicy<T> policy,
        CancellationToken cancellationToken = default) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(resource);
        if (!known.Contains(permission) || !policy.Allows(actor, resource)
            || !await grants.AllowsAsync(actor, permission, cancellationToken).ConfigureAwait(false))
            throw new UnauthorizedAccessException();
    }
}

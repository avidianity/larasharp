using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Authorization;

public sealed class Access(AccessActor actor, IGrants grants, IServiceProvider services)
{
    private static readonly object Denial = new();
    private readonly AccessActor actor = actor ?? throw new ArgumentNullException(nameof(actor));
    private readonly IGrants grants = grants ?? throw new ArgumentNullException(nameof(grants));
    private readonly IServiceProvider services = services ?? throw new ArgumentNullException(nameof(services));

    internal static bool IsDenial(UnauthorizedAccessException exception) => exception.Data.Contains(Denial);

    public async ValueTask DemandAsync<T>(string permission, T resource, CancellationToken cancellationToken = default)
        where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        ArgumentNullException.ThrowIfNull(resource);
        var policy = services.GetKeyedService<IPolicy<T>>(permission);
        if (policy is null || !await grants.AllowsAsync(actor, permission, cancellationToken).ConfigureAwait(false)
            || !policy.Allows(actor, resource))
            throw new UnauthorizedAccessException { Data = { [Denial] = true } };
    }
}

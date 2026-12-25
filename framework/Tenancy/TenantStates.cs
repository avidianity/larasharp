using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy;

/// <summary>Reads which tenants are active with one query, however many tenants have open connections.</summary>
internal sealed class TenantStates(ITenantStore store, ITenantGate gate, TenancyOptions options) : IScopeStates
{
    private static readonly TimeSpan ShortestInterval = TimeSpan.FromSeconds(1);

    public TimeSpan CheckInterval => options.CacheLifetime > ShortestInterval ? options.CacheLifetime : ShortestInterval;

    public async Task<Func<string, ScopeState>> ReadAsync(CancellationToken cancellationToken)
    {
        var tenants = await store.ListAsync(cancellationToken).ConfigureAwait(false);
        var states = tenants.ToDictionary(static tenant => TenancyManager.ScopeOf(tenant), StateOf, StringComparer.Ordinal);
        return scope => states.GetValueOrDefault(scope, ScopeState.Ended);
    }

    /// <summary>A socket of a held tenant waits like one of a paused tenant, and then finds the installation of the tenant.</summary>
    private ScopeState StateOf(Tenant tenant) =>
        StateOf(tenant.Status) is var state && state == ScopeState.Open && gate.Check(tenant) != TenantAccess.Open ? ScopeState.Suspended : state;

    internal static ScopeState StateOf(TenantStatus? status) => status switch
    {
        TenantStatus.Active => ScopeState.Open,
        null or TenantStatus.Closed => ScopeState.Ended,
        _ => ScopeState.Suspended,
    };
}

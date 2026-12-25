using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy;

/// <summary>
/// Takes all work for tenants through the gate. Work that starts inside a visit of the same tenant belongs to that visit,
/// so a tenant that becomes held still finishes what it started.
/// </summary>
internal sealed class TenantVisits(ITenantGate gate)
{
    private static readonly AsyncLocal<TenantVisit?> Ambient = new();

    internal static TenantVisit? Current => Ambient.Value;

    /// <summary>Gets a value indicating whether the gate never refuses work, so nobody needs to look up a tenant only for the gate.</summary>
    internal bool IsAlwaysOpen => gate is OpenTenantGate;

    internal TenantAccess Check(Tenant tenant) => gate.Check(tenant);

    /// <summary>Runs work in a visit of the tenant. The result is false when the gate refused it, and the work did not start.</summary>
    internal Task<bool> TryRunAsync(Tenant tenant, Func<Task> work) => TryRunAsync(tenant, Current, work);

    /// <summary>Runs work that was started from a visit, which can be over by now.</summary>
    internal async Task<bool> TryRunAsync(Tenant tenant, TenantVisit? origin, Func<Task> work)
    {
        if ((Join(tenant, origin) ?? Enter(tenant, origin)) is not { } visit)
            return false;
        Ambient.Value = visit;
        try
        {
            await work().ConfigureAwait(false);
            return true;
        }
        finally
        {
            visit.Leave();
        }
    }

    /// <summary>Creates the refusal of work that cannot wait.</summary>
    internal TenantUnavailableException Refusal(Tenant tenant) => new(
        gate.Check(tenant) == TenantAccess.Elsewhere
            ? $"Another installation works for tenant '{tenant.Code}'."
            : $"Tenant '{tenant.Code}' takes no work at the moment. Try again soon.");

    private static TenantVisit? Join(Tenant tenant, TenantVisit? origin)
    {
        for (var visit = origin; visit is not null; visit = visit.Outer)
        {
            if (visit.IsOf(tenant) && visit.TryJoin())
                return visit;
        }

        return null;
    }

    private TenantVisit? Enter(Tenant tenant, TenantVisit? origin) =>
        gate.TryEnter(tenant) is { } entry ? new TenantVisit(tenant, entry, origin) : null;
}

using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using System.Globalization;

namespace Larasharp.Framework.Tenancy;

/// <summary>Runs scheduled tasks inside tenants, after a new look at the state of each tenant.</summary>
internal sealed class TenantSchedules(
    ITenantStore store, TenancyManager tenancy, TenantVisits visits, TenantDatabasePool pool, TenancyOptions options) : IScheduleScopes
{
    public string Label => "tenant";

    public int MaxParallel => options.ScheduleParallelism;

    public async Task<IReadOnlyList<ScheduleScope>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await store.ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(tenant => tenant.Status != TenantStatus.Closed && visits.Check(tenant) != TenantAccess.Elsewhere)
            .Select(tenant => new ScheduleScope(TenancyManager.ScopeOf(tenant), tenant.Code, tenant.TimeZone, StateOf(tenant)))];

    public async Task<ScheduleScopeState> RunAsync(ScheduleScope scope, Func<IServiceProvider, Task> work, CancellationToken cancellationToken)
    {
        var tenant = await store.FindAsync(Guid.Parse(scope.Key, CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        if (tenant is not { Status: TenantStatus.Active })
            return ScheduleScopeState.Inactive;
        var ran = await visits.TryRunAsync(tenant, async () =>
        {
            try
            {
                await tenancy.RunAsync(tenant, work).ConfigureAwait(false);
            }
            finally
            {
                await pool.CloseUnusedAsync(tenant).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        // A tenant that left this installation since the list was read is held too, so its task is stored and not lost.
        return ran ? ScheduleScopeState.Active : ScheduleScopeState.Held;
    }

    private ScheduleScopeState StateOf(Tenant tenant)
    {
        if (tenant.Status != TenantStatus.Active)
            return ScheduleScopeState.Inactive;
        return visits.Check(tenant) == TenantAccess.Open ? ScheduleScopeState.Active : ScheduleScopeState.Held;
    }
}

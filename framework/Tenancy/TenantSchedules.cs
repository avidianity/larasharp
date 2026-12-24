using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using System.Globalization;

namespace Larasharp.Framework.Tenancy;

/// <summary>Runs scheduled tasks inside tenants, after a new look at the state of each tenant.</summary>
internal sealed class TenantSchedules(ITenantStore store, TenancyManager tenancy, TenantDatabasePool pool, TenancyOptions options) : IScheduleScopes
{
    public string Label => "tenant";

    public int MaxParallel => options.ScheduleParallelism;

    public async Task<IReadOnlyList<ScheduleScope>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await store.ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(static tenant => tenant.Status != TenantStatus.Closed)
            .Select(static tenant => new ScheduleScope(TenancyManager.ScopeOf(tenant), tenant.Code, tenant.TimeZone, tenant.Status == TenantStatus.Active))];

    public async Task<bool> RunAsync(ScheduleScope scope, Func<IServiceProvider, Task> work, CancellationToken cancellationToken)
    {
        var tenant = await store.FindAsync(Guid.Parse(scope.Key, CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        if (tenant is not { Status: TenantStatus.Active })
            return false;
        try
        {
            await tenancy.RunAsync(tenant, work).ConfigureAwait(false);
        }
        finally
        {
            await pool.CloseUnusedAsync(tenant).ConfigureAwait(false);
        }

        return true;
    }
}

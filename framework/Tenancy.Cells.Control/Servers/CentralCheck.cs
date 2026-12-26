using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>Finds what is wrong in the central database alone.</summary>
internal static class CentralCheck
{
    /// <summary>Finds tenants that no cell serves, although the central database has them.</summary>
    internal static IEnumerable<string> FindLostTenants(IReadOnlyList<CheckedTenant> tenants, IReadOnlyList<CellRow> cells)
    {
        var retired = cells.Where(static cell => cell.Status == CellStatus.Retired).Select(static cell => cell.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var tenant in tenants)
        {
            if (tenant is { Cell: null, HasOperation: true })
                yield return $"The creation of tenant '{tenant.Code}' is only half undone. Continue with 'operation:cancel {tenant.Id}'.";
            else if (tenant.Cell is null)
                yield return $"Tenant '{tenant.Code}' has no cell.";
            else if (retired.Contains(tenant.Cell))
                yield return $"Tenant '{tenant.Code}' belongs to cell '{tenant.Cell}', which is retired.";
            else if (tenant is { Status: TenantStatus.Provisioning, HasOperation: true })
                yield return $"Tenant '{tenant.Code}' is not finished. Continue with 'operation:retry {tenant.Id}', or undo it with 'operation:cancel {tenant.Id}'.";
            else if (tenant.Status == TenantStatus.Provisioning)
                yield return $"Tenant '{tenant.Code}' is not finished. Run this command in cell '{tenant.Cell}': {CellCommand.FinishTenant(tenant.Code, tenant.Hostnames)}";
        }
    }

    /// <summary>Finds hostnames that lead to no tenant or to all of them, because the settings of the application reserve them.</summary>
    internal static IEnumerable<string> FindReservedHostnames(IReadOnlyList<CheckedTenant> tenants, TenancyOptions options) =>
        from tenant in tenants
        from hostname in tenant.Hostnames
        where options.IsReservedHost(hostname)
        select $"Tenant '{tenant.Code}' has the hostname '{hostname}', but TENANCY_SHARED_HOSTS or TENANCY_CENTRAL_HOSTS reserves it.";

    /// <summary>Finds queued and failed jobs that no process of the right cell ever takes. Without the database queue there are none here.</summary>
    internal static async Task<List<string>> FindLostJobsAsync(EmbeddedSql sql, CancellationToken cancellationToken) =>
        !await sql.IsTrueAsync("job_tables_exist", cancellationToken).ConfigureAwait(false)
            ? []
            : await sql.ListAsync(
                "list_lost_jobs",
                static reader =>
                {
                    var jobs = $"Queue '{reader.GetString(1)}' has {reader.GetInt64(4)} {reader.GetString(0)} jobs";
                    return (reader.GetBoolean(2), reader.IsDBNull(3)) switch
                    {
                        (false, _) => $"{jobs} without a tenant, and no cell reads this queue.",
                        (_, true) => $"{jobs} of a tenant that does not exist.",
                        _ => $"{jobs} of tenant '{reader.GetString(3)}', but the cell of this tenant does not read this queue. Give it these jobs with 'tenant:take-jobs {reader.GetString(3)}'.",
                    };
                },
                cancellationToken).ConfigureAwait(false);
}

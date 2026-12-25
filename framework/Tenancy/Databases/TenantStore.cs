using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>
/// Reads and changes the tenants and their hostnames in the central database.
/// A central or shared host is no hostname of a tenant, also when a tenant received it before it was reserved.
/// </summary>
internal sealed class TenantStore(IDatabaseManager manager, TimeProvider time, TenancyOptions options) : ITenantStore
{
    private EmbeddedSql Sql => TenantSql.On(manager.CentralConnection().OnWrite());

    public Task<Tenant?> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
        FindAsync("find_tenant_by_id", cancellationToken, ("id", id));

    public Task<Tenant?> FindByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        FindAsync("find_tenant_by_code", cancellationToken, ("code", code));

    public Task<Tenant?> FindByHostnameAsync(string hostname, CancellationToken cancellationToken = default) =>
        TenantHostname.TryNormalize(hostname) is { } normalized && !options.IsReservedHost(normalized)
            ? FindAsync("find_tenant_by_hostname", cancellationToken, ("hostname", normalized))
            : Task.FromResult<Tenant?>(null);

    /// <summary>Finds the tenant of a public key that still works for this purpose.</summary>
    internal Task<Tenant?> FindByKeyAsync(string key, TenantKeyPurpose purpose, CancellationToken cancellationToken) =>
        FindAsync("find_tenant_by_key", cancellationToken, ("key", key), ("purpose", TenantKey.PurposeToString(purpose)), ("now", time.GetUtcNow()));

    public async Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken = default)
    {
        var rows = await Sql.ListAsync("list_tenants", ReadTenant, cancellationToken).ConfigureAwait(false);
        return [.. rows.GroupBy(static row => row.Id).Select(group => WithFirstHostname([.. group]))];
    }

    public async Task<IReadOnlyList<string>> HostnamesAsync(Tenant tenant, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return await Sql.ListAsync("list_hostnames", static reader => reader.GetString(0), cancellationToken, ("tenant_id", tenant.Id)).ConfigureAwait(false);
    }

    internal async Task<ILookup<Guid, string>> AllHostnamesAsync(CancellationToken cancellationToken) =>
        (await Sql.ListAsync("list_all_hostnames", static reader => Tuple.Create(reader.Get<Guid>(0), reader.GetString(1)), cancellationToken).ConfigureAwait(false))
        .ToLookup(static row => row.Item1, static row => row.Item2);

    internal async Task<Tenant> CreateAsync(string code, string name, string timeZone, string databaseName, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var tenant = new Tenant(Guid.CreateVersion7(now), Tenant.ValidateCode(code), name, timeZone, TenantStatus.Provisioning, TenantDatabaseName.Validate(databaseName));
        await Sql.ExecuteAsync(
            "insert_tenant",
            cancellationToken,
            ("id", tenant.Id),
            ("code", tenant.Code),
            ("name", tenant.Name),
            ("time_zone", tenant.TimeZone),
            ("status", Tenant.StatusToString(tenant.Status)),
            ("database_name", tenant.DatabaseName),
            ("now", now)).ConfigureAwait(false);
        return tenant;
    }

    /// <summary>Changes the status only when the tenant still has the expected one, and returns whether it changed.</summary>
    internal async Task<bool> ChangeStatusAsync(Tenant tenant, TenantStatus status, CancellationToken cancellationToken) =>
        await Sql.ExecuteAsync(
            "update_tenant_status",
            cancellationToken,
            ("id", tenant.Id),
            ("expected", Tenant.StatusToString(tenant.Status)),
            ("status", Tenant.StatusToString(status)),
            ("now", time.GetUtcNow())).ConfigureAwait(false) > 0;

    /// <summary>Gives a hostname to a tenant and returns the tenant that has it now, which can be another one.</summary>
    internal async Task<Tenant?> AddHostnameAsync(Tenant tenant, string hostname, CancellationToken cancellationToken)
    {
        await Sql.ExecuteAsync(
            "insert_hostname", cancellationToken, ("hostname", hostname), ("tenant_id", tenant.Id), ("now", time.GetUtcNow())).ConfigureAwait(false);
        return await FindByHostnameAsync(hostname, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<bool> RemoveHostnameAsync(Tenant tenant, string hostname, CancellationToken cancellationToken) =>
        await Sql.ExecuteAsync("delete_hostname", cancellationToken, ("tenant_id", tenant.Id), ("hostname", hostname)).ConfigureAwait(false) > 0;

    private async Task<Tenant?> FindAsync(string query, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        await Sql.ListAsync(query, ReadTenant, cancellationToken, parameters).ConfigureAwait(false) is { Count: > 0 } rows
            ? WithFirstHostname(rows)
            : null;

    /// <summary>Every query returns a row for each hostname of a tenant, the oldest one first.</summary>
    private Tenant WithFirstHostname(List<Tenant> rows) => rows[0] with
    {
        Hostname = rows.Select(static row => row.Hostname).FirstOrDefault(hostname => !options.IsReservedHost(hostname)),
    };

    private static Tenant ReadTenant(DbDataReader reader) => new(
        reader.Get<Guid>(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        Tenant.ParseStatus(reader.GetString(4)),
        reader.GetString(5))
    {
        Hostname = reader.IsDBNull(6) ? null : reader.GetString(6),
    };
}

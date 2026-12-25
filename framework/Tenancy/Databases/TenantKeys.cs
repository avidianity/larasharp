using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Reads and changes the public keys of the tenants. A tenant has one current key for each purpose, and replaced keys that still work.</summary>
internal sealed class TenantKeys(IDatabaseManager manager, TimeProvider time)
{
    private IDatabaseConnection Connection => manager.CentralConnection().OnWrite();

    /// <summary>Returns the keys that work now, with the current key of each purpose first.</summary>
    internal async Task<IReadOnlyList<TenantKey>> ListAsync(Tenant tenant, CancellationToken cancellationToken) =>
        await TenantSql.On(Connection).ListAsync(
            "list_keys",
            static reader => new TenantKey(
                reader.GetString(0), TenantKey.ParsePurpose(reader.GetString(1)), reader.IsDBNull(2) ? null : reader.Get<DateTimeOffset>(2)),
            cancellationToken,
            ("tenant_id", tenant.Id), ("now", time.GetUtcNow())).ConfigureAwait(false);

    internal Task CreateAsync(Tenant tenant, TenantKeyPurpose purpose, CancellationToken cancellationToken) =>
        InsertAsync(TenantSql.On(Connection), tenant, purpose, cancellationToken);

    /// <summary>Gives the tenant a new current key. The old one works until the given time has passed.</summary>
    internal Task ReplaceAsync(Tenant tenant, TenantKeyPurpose purpose, TimeSpan keep, CancellationToken cancellationToken)
    {
        var connection = Connection;
        return connection.TransactionAsync(async _ =>
        {
            var sql = TenantSql.On(connection);
            var now = time.GetUtcNow();
            var name = TenantKey.PurposeToString(purpose);
            // Replacements of one tenant run one after another. Without the lock, a waiting one would not see the key that the first one created.
            await sql.ExecuteAsync("lock_tenant", cancellationToken, ("id", tenant.Id)).ConfigureAwait(false);
            if (await sql.ExecuteAsync(
                    "expire_key", cancellationToken, ("tenant_id", tenant.Id), ("purpose", name), ("expires_at", now + keep)).ConfigureAwait(false) == 0)
                throw new TenancyException($"Tenant '{tenant.Code}' has no current {name} key. Use --create={name}.");
            await sql.ExecuteAsync("delete_expired_keys", cancellationToken, ("tenant_id", tenant.Id), ("now", now)).ConfigureAwait(false);
            await InsertAsync(sql, tenant, purpose, cancellationToken).ConfigureAwait(false);
        }, cancellationToken: cancellationToken);
    }

    internal async Task RemoveAsync(Tenant tenant, string value, CancellationToken cancellationToken)
    {
        if (await TenantSql.On(Connection).ExecuteAsync("delete_key", cancellationToken, ("tenant_id", tenant.Id), ("key", value)).ConfigureAwait(false) == 0)
            throw new TenancyException($"Tenant '{tenant.Code}' does not have the key '{value}'.");
    }

    private async Task InsertAsync(EmbeddedSql sql, Tenant tenant, TenantKeyPurpose purpose, CancellationToken cancellationToken)
    {
        var name = TenantKey.PurposeToString(purpose);
        var inserted = await sql.ExecuteAsync(
            "insert_key",
            cancellationToken,
            ("key", TenantKey.NewValue()),
            ("tenant_id", tenant.Id),
            ("purpose", name),
            ("now", time.GetUtcNow())).ConfigureAwait(false);
        if (inserted == 0)
            throw new TenancyException($"Tenant '{tenant.Code}' already has a {name} key. Use --replace={name} for a new one.");
    }
}

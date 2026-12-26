using Larasharp.Framework.Database;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>What the central database says about one tenant.</summary>
/// <param name="Id">The id.</param>
/// <param name="Code">The short name.</param>
/// <param name="Status">The lifecycle state.</param>
/// <param name="Database">The name of its database.</param>
/// <param name="IsMoving">Whether a move holds it, so its database can be closed.</param>
/// <param name="Cell">The name of its cell, or null.</param>
/// <param name="Hostnames">Its hostnames, with the one for links first.</param>
/// <param name="HasOperation">Whether the operation that creates it is not finished. Both have the same id.</param>
internal sealed record CheckedTenant(
    Guid Id, string Code, TenantStatus Status, string Database, bool IsMoving, string? Cell, IReadOnlyList<string> Hostnames, bool HasOperation)
{
    internal static Task<List<CheckedTenant>> ListAsync(EmbeddedSql sql, CancellationToken cancellationToken) => sql.ListAsync(
        "list_checked_tenants",
        static reader => new CheckedTenant(
            reader.Get<Guid>(0),
            reader.GetString(1),
            Tenant.ParseStatus(reader.GetString(2)),
            reader.GetString(3),
            reader.GetBoolean(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.Get<string[]>(6),
            reader.GetBoolean(7)),
        cancellationToken);
}

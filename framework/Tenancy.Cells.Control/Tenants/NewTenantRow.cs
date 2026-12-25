using Larasharp.Framework.Database;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Tenants;

/// <summary>The tenant of one operation, as the central database has it. Its id is the id of the operation.</summary>
/// <param name="Id">The id of the tenant and of the operation.</param>
/// <param name="Code">The permanent short name.</param>
/// <param name="Status">The lifecycle state.</param>
/// <param name="DatabaseName">The name of its database, which no other attempt ever uses.</param>
/// <param name="HasCell">False after a cancellation took the tenant from its cell.</param>
internal sealed record NewTenantRow(Guid Id, string Code, TenantStatus Status, string DatabaseName, bool HasCell)
{
    /// <summary>Gets a value indicating whether a cancellation began. Only a cancellation makes this state, because closing a tenant keeps its cell.</summary>
    internal bool IsGivenUp => Status == TenantStatus.Closed && !HasCell;

    /// <summary>
    /// Builds a new name for each attempt. A suspended process of an earlier attempt can then still create or drop only its own database,
    /// and never the one that a later attempt gave to the tenant.
    /// </summary>
    internal static string NewDatabaseName(string code) => $"{code[..Math.Min(code.Length, 30)].Replace('-', '_')}_{Guid.NewGuid():N}";

    internal static Task<NewTenantRow?> FindAsync(EmbeddedSql sql, Guid id, CancellationToken cancellationToken) =>
        sql.FirstAsync("find_new_tenant", Read, cancellationToken, ("id", id));

    /// <summary>Finds the tenant that another operation with the same input created, while it is still in the cell of the input.</summary>
    internal static Task<NewTenantRow?> FindSameAsync(EmbeddedSql sql, string cell, string input, CancellationToken cancellationToken) =>
        sql.FirstAsync("find_same_tenant", Read, cancellationToken, ("cell", cell), ("input", input));

    private static NewTenantRow Read(DbDataReader reader) =>
        new(reader.Get<Guid>(0), reader.GetString(1), Tenant.ParseStatus(reader.GetString(2)), reader.GetString(3), reader.GetBoolean(4));
}

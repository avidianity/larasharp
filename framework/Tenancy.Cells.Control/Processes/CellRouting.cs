using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Processes;

/// <summary>The revision of the routing, which tells every process that a cell or the cell of a tenant changed.</summary>
internal static class CellRouting
{
    /// <summary>
    /// Raises the revision and returns it. It must be in the transaction that changes the routing.
    /// Otherwise a process could confirm the revision without the change.
    /// </summary>
    internal static async Task<long> RaiseAsync(CentralSession session, CancellationToken cancellationToken)
    {
        if (!session.HasTransaction)
            throw new InvalidOperationException("Raise the revision in the transaction that changes the routing.");
        var revisions = await session.Sql.ListAsync("raise_revision", static reader => reader.GetInt64(0), cancellationToken).ConfigureAwait(false);
        return revisions is [var revision]
            ? revision
            : throw new TenancyException("Table 'framework.cell_routing' has no row. Restore the central database, or run: insert into framework.cell_routing (revision) values (1)");
    }
}

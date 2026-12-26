using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Processes;

/// <summary>
/// The revision of the routing, which tells every process that a cell or the cell of a tenant changed.
/// Each change gets a random value. A number could come a second time after a failover or a restored backup,
/// and a process that saw the lost change would then confirm a change that it does not know.
/// </summary>
internal static class CellRouting
{
    /// <summary>
    /// Writes a new revision and returns it. It must be in the transaction that changes the routing.
    /// Otherwise a process could confirm the revision without the change.
    /// An operation that continues after a kill raises again, and waits only for the revision of its own run.
    /// </summary>
    internal static async Task<Guid> RaiseAsync(CentralSession session, CancellationToken cancellationToken)
    {
        if (!session.HasTransaction)
            throw new InvalidOperationException("Raise the revision in the transaction that changes the routing.");
        var revisions = await session.Sql.ListAsync("raise_revision", static reader => reader.Get<Guid>(0), cancellationToken).ConfigureAwait(false);
        return revisions is [var revision]
            ? revision
            : throw new TenancyException("Table 'framework.cell_routing' has no row. Restore the central database, or run: insert into framework.cell_routing default values");
    }

    /// <summary>Reads the revision, so a check can tell whether a cell or a tenant changed meanwhile.</summary>
    internal static async Task<Guid> ReadAsync(EmbeddedSql sql, CancellationToken cancellationToken) =>
        (await sql.ListAsync("read_revision", static reader => reader.Get<Guid>(0), cancellationToken).ConfigureAwait(false)).FirstOrDefault();
}

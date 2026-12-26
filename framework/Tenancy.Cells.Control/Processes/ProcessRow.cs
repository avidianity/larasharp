using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Central;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Processes;

/// <summary>A row of <c>framework.cell_instances</c>. A process that ended in an orderly way has no row.</summary>
/// <param name="Id">The id of the process.</param>
/// <param name="Role">One of <c>router</c>, <c>serve</c>, <c>queue</c>, <c>schedule</c> and <c>command</c>.</param>
/// <param name="Host">The name of its machine, only for people.</param>
/// <param name="Version">The version of the application.</param>
/// <param name="SeenRevision">The revision of the routing that it uses, or null before the first one.</param>
/// <param name="Busy">The tenants that have running work.</param>
/// <param name="IsStopping">Whether it got the signal to stop.</param>
/// <param name="Silence">The time since its last heartbeat, measured only with the clock of the database.</param>
internal sealed record ProcessRow(
    Guid Id,
    string Role,
    string Host,
    string Version,
    Guid? SeenRevision,
    IReadOnlyList<Guid> Busy,
    bool IsStopping,
    TimeSpan Silence)
{
    /// <summary>A process admits nothing 15 seconds after its last answered heartbeat. The rest is a margin for a slow machine.</summary>
    internal static readonly TimeSpan SilentAfter = TimeSpan.FromSeconds(30);

    /// <summary>The usual jobs and requests have reached their limits after this time.</summary>
    internal static readonly TimeSpan EndedAfter = TimeSpan.FromMinutes(5);

    /// <summary>Gets the name of the process for the operator.</summary>
    internal string Label => $"Process {Id} ({Role} on {Host})";

    /// <summary>Reads the processes of a cell, or the routers when the cell is null.</summary>
    internal static Task<List<ProcessRow>> ListAsync(EmbeddedSql sql, Guid? cell, CancellationToken cancellationToken) =>
        sql.ListAsync("list_processes", Read, cancellationToken, ("cell_id", cell));

    /// <summary>Decides whether a change of the routing still has to wait for this process.</summary>
    /// <param name="revision">The revision that <see cref="CellRouting.RaiseAsync"/> returned in this run of the operation.</param>
    /// <param name="tenant">The tenant that must have no running work, or null when only the routing matters.</param>
    internal ProcessStanding StandingAt(Guid revision, Guid? tenant = null)
    {
        if (SeenRevision == revision && (tenant is not { } id || !Busy.Contains(id)))
            return ProcessStanding.Confirmed;
        if (Silence >= EndedAfter)
            return ProcessStanding.Ended;
        return Silence >= SilentAfter ? ProcessStanding.Silent : ProcessStanding.Waiting;
    }

    private static ProcessRow Read(DbDataReader reader) => new(
        reader.Get<Guid>(0),
        reader.GetString(1),
        CellText.Clean(reader.GetString(2)),
        CellText.Clean(reader.GetString(3)),
        reader.GetNullable<Guid>(4),
        reader.GetFieldValue<Guid[]>(5),
        reader.GetBoolean(6),
        TimeSpan.FromSeconds(reader.GetDouble(7)));
}

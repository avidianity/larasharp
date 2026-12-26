using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>What still uses a cell.</summary>
/// <param name="Tenants">The tenants that belong to it.</param>
/// <param name="Moves">The moves from it or into it that are not finished.</param>
/// <param name="Jobs">The jobs in its queues.</param>
/// <param name="FailedJobs">The failed jobs of its queues.</param>
/// <param name="Processes">Its processes, also those that do not answer.</param>
internal sealed record CellUse(long Tenants, long Moves, long Jobs, long FailedJobs, IReadOnlyList<ProcessRow> Processes)
{
    internal static async Task<CellUse> ReadAsync(EmbeddedSql sql, CellRow cell, CancellationToken cancellationToken)
    {
        var processes = await ProcessRow.ListAsync(sql, cell.Id, cancellationToken).ConfigureAwait(false);
        return await sql.FirstAsync(
            "read_cell_use",
            reader => new CellUse(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), processes),
            cancellationToken,
            ("id", cell.Id),
            ("name", cell.Name)).ConfigureAwait(false) ?? new CellUse(0, 0, 0, 0, processes);
    }

    /// <summary>Returns everything that must end before the cell can go, or null.</summary>
    internal string? FindReason()
    {
        string[] reasons =
        [
            .. Count(Tenants, "tenants", "move them to another cell"),
            .. Count(Moves, "unfinished moves", "finish them or go back"),
            .. Count(Jobs, "waiting jobs", "let its workers finish them"),
            .. Count(FailedJobs, "failed jobs", "run them again, or delete them with queue:forget"),
            .. Processes.Where(IsAlive).Select(static process => $"a running process: {process.Role} on {process.Host} (stop it, and wait {ProcessRow.SilentAfter.TotalSeconds:0} seconds if it was killed)"),
        ];
        return reasons.Length == 0 ? null : string.Join("; ", reasons);
    }

    /// <summary>Tells the operator which processes lost their sessions, after the login of the cell was blocked.</summary>
    internal void WarnOfProcesses(ConsoleOutput output)
    {
        foreach (var process in Processes)
            output.Warn($"{process.Label} did not end itself, so its database sessions were ended. Make sure that it does not run any more, because its old work could still write files or call other systems.");
    }

    internal static bool IsAlive(ProcessRow process) => process.Silence < ProcessRow.SilentAfter;

    /// <summary>Gets the number of processes of each role.</summary>
    internal string DescribeProcesses()
    {
        var groups = Processes
            .CountBy(static process => IsAlive(process) ? process.Role : $"{process.Role} without an answer")
            .OrderBy(static group => group.Key, StringComparer.Ordinal);
        return string.Join(", ", groups.Select(static group => $"{group.Value} {group.Key}"));
    }

    private static string[] Count(long count, string what, string advice) => count == 0 ? [] : [$"{what}: {count} ({advice})"];
}

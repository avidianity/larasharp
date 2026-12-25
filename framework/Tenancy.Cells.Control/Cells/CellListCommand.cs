using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Cells;

[CommandSignature("cell:list", "Show the cells with their tenants, jobs and processes.")]
internal sealed class CellListCommand(ControlDatabase central) : ControlCommand(central)
{
    private static readonly string[] Headers =
        ["Cell", "Status", "Version", "Address", "Database server", "Database login", "Tenants", "Moves", "Jobs", "Failed jobs", "Processes"];

    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var cells = await CellRow.ListAsync(Central.Sql, context.CancellationToken).ConfigureAwait(false);
        List<IReadOnlyList<string>> rows = [];
        foreach (var cell in cells)
        {
            var use = await CellUse.ReadAsync(Central.Sql, cell, context.CancellationToken).ConfigureAwait(false);
            rows.Add([
                cell.Name,
                cell.Status,
                cell.Version ?? $"{cell.VersionLine}.x",
                cell.ApiUrl ?? "-",
                cell.DatabaseServer ?? "central",
                CellLogins.NameOf(cell),
                .. new[] { use.Tenants, use.Moves, use.Jobs, use.FailedJobs }.Select(static count => count.ToString(CultureInfo.InvariantCulture)),
                use.Processes.Count == 0 ? "-" : use.DescribeProcesses(),
            ]);
        }

        if (rows.Count == 0)
            context.Output.Line("There is no cell. Create one with 'cell:create'.");
        else
            context.Output.Table(Headers, rows);
        return CommandExitCodes.Success;
    }
}

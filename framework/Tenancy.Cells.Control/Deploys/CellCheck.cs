using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Migrations;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Tells whether a version may go to a cell, and changes nothing.</summary>
internal sealed class CellCheck(ControlDatabase central, PendingMigrations migrations)
{
    /// <exception cref="TenancyException">The cell does not exist or is retired.</exception>
    internal async Task<IReadOnlyList<string>> FindProblemsAsync(string name, ApplicationDescription description, CancellationToken cancellationToken)
    {
        var cell = await CellRow.GetAsync(central.Sql, name, cancellationToken).ConfigureAwait(false);
        if (cell.Status == CellStatus.Retired)
            throw new TenancyException($"Cell '{name}' is retired, so it gets no new version.");
        var cells = await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false);
        List<string> problems = [];
        ApplicationDescription? running = null;
        try
        {
            running = cell.ReadDescription();
        }
        catch (TenancyException error)
        {
            problems.Add(error.Message);
        }

        problems.AddRange(VersionCheck.FindProblems(cell, cells, description, running));

        // Without a description nobody knows what a running process uses. Only a cell that never had a process has no version.
        var isNew = cell.Version is null && (await ProcessRow.ListAsync(central.Sql, cell.Id, cancellationToken).ConfigureAwait(false)).Count == 0;
        problems.AddRange(await migrations.FindProblemsAsync(
            cell,
            cells,
            description.Migrations,
            isNew ? RunningVersion.None : new RunningVersion(running?.Migrations.Central ?? []),
            isNew ? RunningVersion.None : new RunningVersion(running?.Migrations.Tenant ?? []),
            cancellationToken).ConfigureAwait(false));
        return problems;
    }
}

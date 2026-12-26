using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>
/// Sends the requests of a cell to another version. It closes no tenant, so a failure keeps no other operation back.
/// Until the transaction nothing has changed. After it the cell has the new version, and each run waits for the routers again.
/// </summary>
internal sealed class SwitchCellAction(ControlDatabase central, TimeProvider time)
    : OperationAction<SwitchCellInput>("cell.switch", DeployInputJson.Default.SwitchCellInput)
{
    private static readonly TimeSpan ProcessLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RouterLimit = TimeSpan.FromSeconds(30);

    /// <summary>A router can have chosen the old address just before it confirmed the new one.</summary>
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(5);

    protected override Task RunAsync(SwitchCellInput input, OperationRun run, CancellationToken cancellationToken) =>
        IdleCell.RunAsync(central, () => SwitchAsync(input, run, cancellationToken));

    protected override Task CancelAsync(SwitchCellInput input, OperationRun run, CancellationToken cancellationToken) => IdleCell.RunAsync(central, async () =>
    {
        var cell = (await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false)).Find(cell => cell.Id == input.Id);
        if (cell is not null && IsSwitched(cell, input))
        {
            throw new TenancyException(
                $"Cell '{input.Name}' already uses version {input.Version} at {input.Url}, so there is no way back. Finish this operation with 'operation:retry {run.Id}'. Then switch to the old version with 'cell:switch' and its address.");
        }
    });

    private async Task SwitchAsync(SwitchCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var description = ApplicationDescription.ParseStored(input.Name, input.Description);
        input.Check(description.Version);
        var cells = await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false);
        var cell = Find(input, cells);
        string[] otherVersions = [.. cells.Select(static other => other.Version).OfType<string>().Where(version => version != input.Version)];
        await WaitForProcessesAsync(input, cell, otherVersions, description, run, cancellationToken).ConfigureAwait(false);
        var revision = await ChangeAsync(input, cell, run, cancellationToken).ConfigureAwait(false);
        await WaitForRoutersAsync(input, revision, run, cancellationToken).ConfigureAwait(false);
        run.Output.Line(IsSwitched(cell, input)
            ? $"  All routers use {input.Url}. The processes at any older address may stop now."
            : $"  All routers use {input.Url}. The processes of version {cell.Version} at {cell.ApiUrl} may stop now.");
        run.Output.Line("  Stop them with SIGTERM, and give them enough time to finish their open requests and jobs.");
    }

    private static bool IsSwitched(CellRow cell, SwitchCellInput input) => (cell.Version, cell.ApiUrl) == (input.Version, input.Url);

    /// <exception cref="TenancyException">The cell cannot get this version or address.</exception>
    private static CellRow Find(SwitchCellInput input, List<CellRow> cells)
    {
        var cell = cells.Find(cell => cell.Id == input.Id) ?? throw new TenancyException($"There is no cell '{input.Name}' any more.");
        if (cell.Status is not (CellStatus.Active or CellStatus.Draining))
            throw new TenancyException($"Cell '{cell.Name}' is {cell.Status}. Only a cell that is active or draining can switch to another version.");
        if (VersionLine.FindProblem(cell, input.Version) is { } line)
            throw new TenancyException(line);
        if (cell.ApiUrl == input.Url && cell.Version != input.Version)
            throw new TenancyException($"Version {cell.Version} already uses the address {input.Url}. Start the processes of version {input.Version} at another address, so the old ones can finish their requests.");
        if (cells.Find(other => other.Id != cell.Id && other.Status != CellStatus.Retired && other.ApiUrl == input.Url) is { } owner)
            throw new TenancyException($"The address {input.Url} belongs to cell '{owner.Name}'.");
        return cell;
    }

    /// <exception cref="TenancyException">The new version is not ready. Nothing has changed.</exception>
    private async Task WaitForProcessesAsync(
        SwitchCellInput input, CellRow cell, string[] otherVersions, ApplicationDescription description, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"wait for version {input.Version} at {input.Url}", cancellationToken).ConfigureAwait(false);
        string[] newJobs = cell.ReadDescription() is { } running ? [.. description.Jobs.Except(running.Jobs, StringComparer.Ordinal)] : [];
        List<ProcessRow> processes = [];
        string? problem = null;
        var isReady = await Waiting.UntilAsync(async token =>
        {
            processes = await ProcessRow.ListAsync(run.Session.Sql, cell.Id, token).ConfigureAwait(false);
            processes.RemoveAll(static process => process.IsStopping || process.Silence >= ProcessRow.SilentAfter);
            problem = FindProcessProblem(input.Version, newJobs, processes)
                ?? await CellProbe.FindProblemAsync(input.Url, otherVersions, token).ConfigureAwait(false);
            return problem is null;
        }, ProcessLimit, time, cancellationToken).ConfigureAwait(false);
        if (!isReady)
            throw new TenancyException($"{problem} The cell did not change, and the old version still gets all requests. Repeat the command when the new version is ready.");
        foreach (var role in (string[])["queue", "schedule"])
        {
            if (!processes.Exists(process => process.Role == role && process.Version == input.Version))
                run.Output.Warn($"No '{role}' process of version {input.Version} runs in cell '{cell.Name}'. Start one before you stop the old one.");
        }
    }

    private static string? FindProcessProblem(string version, string[] newJobs, List<ProcessRow> processes)
    {
        if (!processes.Exists(process => process.Role == "serve" && process.Version == version))
            return $"No 'serve' process of version {version} runs in this cell.";
        var old = processes.Where(process => process.Role == "queue" && process.Version != version).ToList();
        return newJobs.Length > 0 && old.Count > 0
            ? $"An old worker would fail the new jobs {CellText.Clean(string.Join(", ", newJobs))}. Stop it first: {string.Join(", ", old.Select(static process => process.Label))}."
            : null;
    }

    private static async Task<Guid> ChangeAsync(SwitchCellInput input, CellRow cell, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"send the requests of cell '{input.Name}' to {input.Url}", cancellationToken).ConfigureAwait(false);
        if (!IsSwitched(cell, input))
            run.Output.Line($"  To switch back later, run 'cell:switch {cell.Name} --version={cell.Version} --url={cell.ApiUrl}' with the description of that version.");
        return await run.Session.TransactionAsync(async () =>
        {
            var changed = await run.Session.Sql.ExecuteAsync(
                "switch_cell",
                cancellationToken,
                ("id", input.Id),
                ("api_url", input.Url),
                ("version", input.Version),
                ("description", input.Description)).ConfigureAwait(false);
            return changed == 1
                ? await CellRouting.RaiseAsync(run.Session, cancellationToken).ConfigureAwait(false)
                : throw new TenancyException($"Cell '{input.Name}' changed while this operation ran. Look at it with 'cell:list'.");
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <exception cref="TenancyException">A router answers, but does not use the new address.</exception>
    private async Task WaitForRoutersAsync(SwitchCellInput input, Guid revision, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync("wait for the routers to use the new address", cancellationToken).ConfigureAwait(false);
        var open = await ProcessWait.ForRevisionAsync(run, cell: null, revision, RouterLimit, time, cancellationToken).ConfigureAwait(false);
        if (open.Count > 0)
        {
            throw new TenancyException(
                $"Cell '{input.Name}' uses {input.Url} now, but these routers did not follow in {RouterLimit.TotalSeconds:0} seconds, so they can still send requests to the old address: {string.Join(", ", open.Select(static router => router.Label))}. Do not stop the old processes. Look at the routers, and repeat the command.");
        }

        await run.StepAsync("let the last requests to the old address end", cancellationToken).ConfigureAwait(false);
        await Task.Delay(Rest, time, cancellationToken).ConfigureAwait(false);
    }
}

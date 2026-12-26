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
        if (cell is not null && input.IsDoneFor(cell))
        {
            throw new TenancyException(
                $"Cell '{input.Name}' already uses version {input.Version} at {input.Url}, so there is no way back. Finish this operation with 'operation:retry {run.Id}'. Then switch to the old version with 'cell:switch' and its address.");
        }
    });

    private async Task SwitchAsync(SwitchCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var description = ApplicationDescription.ParseStored(input.Name, input.Description);
        var cell = Find(input, await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false));
        string[] newJobs = cell.ReadDescription() is { } running ? [.. description.Jobs.Except(running.Jobs, StringComparer.Ordinal)] : [];
        await WaitForProcessesAsync(input, cell, newJobs, run, cancellationToken).ConfigureAwait(false);
        var revision = await ChangeAsync(input, run, cancellationToken).ConfigureAwait(false);
        await WaitForRoutersAsync(input, revision, run, cancellationToken).ConfigureAwait(false);

        // The operator stops the old processes now, so the new ones must still be there.
        if ((await ProbeAsync(input, newJobs, run, cancellationToken).ConfigureAwait(false)).Problem is { } problem)
            throw new TenancyException($"{problem} {KeepOld(input)}");
        run.Output.Line($"  All routers use {input.Url}. The processes of {input.Old} may stop now.");
        run.Output.Line("  Stop them with SIGTERM, and give them enough time to finish their open requests and jobs.");
    }

    /// <exception cref="TenancyException">The cell cannot get this version or address.</exception>
    private static CellRow Find(SwitchCellInput input, List<CellRow> cells)
    {
        var cell = cells.Find(cell => cell.Id == input.Id) ?? throw new TenancyException($"There is no cell '{input.Name}' any more.");
        if (cell.Status is not (CellStatus.Active or CellStatus.Draining))
            throw new TenancyException($"Cell '{cell.Name}' is {cell.Status}. Only a cell that is active or draining can switch to another version.");
        if (VersionLine.FindProblem(cell, input.Version) is { } line)
            throw new TenancyException(line);
        if (!input.IsDoneFor(cell) && !input.IsOpenFor(cell))
            throw new TenancyException($"Cell '{cell.Name}' uses version {cell.Version} at {cell.ApiUrl} now, and not {input.Old} as at the start of this operation. This run changed nothing. Start a new operation with 'cell:switch'.");
        if (cell.Version != input.Version && CellAddress.IsSame(cell.ApiUrl, input.Url))
            throw new TenancyException($"Version {cell.Version} already uses the address {input.Url}. Start the processes of version {input.Version} at another address, so the old ones can finish their requests.");
        return CellAddress.FindOwner(cells, cell.Id, input.Url) is { } owner ? throw new TenancyException(owner) : cell;
    }

    /// <summary>Tells the operator what to do when the cell already has the new version, but something is wrong.</summary>
    private static string KeepOld(SwitchCellInput input) =>
        $"Cell '{input.Name}' already uses {input.Url}. Do not stop the processes of {input.Old}. Correct the problem and repeat the command. To switch back, run {SwitchBack(input)}";

    private static string SwitchBack(SwitchCellInput input) =>
        $"'cell:switch {input.Name} --version={input.OldVersion} --url={input.OldUrl}' with the description of that version.";

    /// <exception cref="TenancyException">The new version is not ready. This run has changed nothing.</exception>
    private async Task WaitForProcessesAsync(SwitchCellInput input, CellRow cell, string[] newJobs, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"wait for version {input.Version} at {input.Url}", cancellationToken).ConfigureAwait(false);
        var probe = new CellProbe(null, HasVersion: false);
        var isReady = await Waiting.UntilAsync(
            async token => (probe = await ProbeAsync(input, newJobs, run, token).ConfigureAwait(false)).Problem is null, ProcessLimit, time, cancellationToken).ConfigureAwait(false);
        if (!isReady)
        {
            throw new TenancyException(input.IsDoneFor(cell)
                ? $"{probe.Problem} {KeepOld(input)}"
                : $"{probe.Problem} The cell did not change, and {input.Old} still gets its requests. Repeat the command when the new version is ready.");
        }

        if (!probe.HasVersion)
            run.Output.Warn($"The address {input.Url} does not name its version, so make sure that version {input.Version} answers there.");
        var processes = await ListProcessesAsync(input, run, cancellationToken).ConfigureAwait(false);
        foreach (var role in (string[])["queue", "schedule"])
        {
            if (!processes.Exists(process => process.Role == role && process.Version == input.Version))
                run.Output.Warn($"No '{role}' process of version {input.Version} runs in cell '{cell.Name}'. Start one before you stop the old one.");
        }
    }

    /// <summary>Looks whether the new version can serve the cell at this moment: first at its processes, and then at its address.</summary>
    private static async Task<CellProbe> ProbeAsync(SwitchCellInput input, string[] newJobs, OperationRun run, CancellationToken cancellationToken) =>
        FindProcessProblem(input.Version, newJobs, await ListProcessesAsync(input, run, cancellationToken).ConfigureAwait(false)) is { } problem
            ? new CellProbe(problem, HasVersion: false)
            : await CellProbe.SendAsync(input.Url, input.Version, cancellationToken).ConfigureAwait(false);

    private static async Task<List<ProcessRow>> ListProcessesAsync(SwitchCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var processes = await ProcessRow.ListAsync(run.Session.Sql, input.Id, cancellationToken).ConfigureAwait(false);
        processes.RemoveAll(static process => process.IsStopping || process.Silence >= ProcessRow.SilentAfter);
        return processes;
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

    private static async Task<Guid> ChangeAsync(SwitchCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"send the requests of cell '{input.Name}' to {input.Url}", cancellationToken).ConfigureAwait(false);
        run.Output.Line($"  To switch back later, run {SwitchBack(input)}");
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
                $"These routers did not follow in {RouterLimit.TotalSeconds:0} seconds, so they can still send requests to the old address: {string.Join(", ", open.Select(static router => router.Label))}. {KeepOld(input)}");
        }

        await run.StepAsync("let the last requests to the old address end", cancellationToken).ConfigureAwait(false);
        await Task.Delay(Rest, time, cancellationToken).ConfigureAwait(false);
    }
}

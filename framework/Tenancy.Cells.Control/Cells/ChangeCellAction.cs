using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>What <c>cell:drain</c> and <c>cell:retire</c> have in common. Neither closes a tenant, so a failure of them never keeps other operations back.</summary>
/// <param name="name">The name of the action.</param>
/// <param name="changedStatus">The status that the action sets.</param>
/// <param name="central">The central database.</param>
/// <param name="time">The clock for the wait.</param>
internal abstract class ChangeCellAction(string name, string changedStatus, ControlDatabase central, TimeProvider time)
    : OperationAction<ChangeCellInput>(name, CellInputJson.Default.ChangeCellInput)
{
    private static readonly TimeSpan RouterLimit = TimeSpan.FromSeconds(30);

    protected ControlDatabase Central => central;

    protected sealed override Task RunAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken) =>
        IdleCell.RunAsync(central, () => ApplyAsync(input, run, cancellationToken));

    protected sealed override Task CancelAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken) =>
        IdleCell.RunAsync(central, () => UndoAsync(input, run, cancellationToken));

    protected abstract Task ApplyAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken);

    protected abstract Task UndoAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken);

    /// <summary>Reads the cell before the first change, or returns null when it was removed.</summary>
    protected async Task<CellRow?> FindAsync(ChangeCellInput input, CancellationToken cancellationToken) =>
        (await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false)).Find(cell => cell.Id == input.Id);

    /// <summary>Gives the cell its new status with one statement, unless it has it already, and returns the new revision.</summary>
    /// <exception cref="TenancyException">The statement found that something changed since the check.</exception>
    protected async Task<Guid> ChangeAsync(CellRow cell, string sql, OperationRun run, CancellationToken cancellationToken) =>
        await RaiseAsync(
            run,
            async () => cell.Status == changedStatus
                || await run.Session.Sql.ExecuteAsync(sql, cancellationToken, ("id", cell.Id), ("name", cell.Name), ("status", cell.Status)).ConfigureAwait(false) == 1,
            cancellationToken).ConfigureAwait(false)
        ?? throw new TenancyException($"Cell '{cell.Name}' changed at the same moment, or got a tenant, a move or a job. Look at it with 'cell:list'.");

    /// <summary>
    /// Waits until each router uses the revision. Requests without a tenant go to one active cell, so a router that does not know the change
    /// could still send them to this one.
    /// </summary>
    /// <exception cref="TenancyException">A router answers, but does not use the change.</exception>
    protected async Task WaitForRoutersAsync(string cell, Guid revision, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"wait for the routers to use the change of cell '{cell}'", cancellationToken).ConfigureAwait(false);
        var open = await ProcessWait.ForRevisionAsync(run, cell: null, revision, RouterLimit, time, cancellationToken).ConfigureAwait(false);
        if (open.Count > 0)
        {
            throw new TenancyException(
                $"Cell '{cell}' is {changedStatus}, but these routers did not use the change in {RouterLimit.TotalSeconds:0} seconds, so they can still send it requests without a tenant: {string.Join(", ", open.Select(static router => router.Label))}. Look at them, and repeat the command.");
        }
    }

    /// <summary>Gives the cell the status back that the operator saw, unless a later operation of the same kind finished.</summary>
    /// <param name="input">The input of the operation.</param>
    /// <param name="more">What else must be right before the cell has its old status again.</param>
    /// <param name="run">The run of the operation.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    protected async Task RestoreAsync(ChangeCellInput input, Func<Task> more, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"make cell '{input.Name}' {input.Status} again", cancellationToken).ConfigureAwait(false);
        await RaiseAsync(
            run,
            async () =>
            {
                var changed = await run.Session.Sql.ExecuteAsync(
                    "restore_cell_status",
                    cancellationToken,
                    ("id", input.Id),
                    ("status", input.Status),
                    ("changed_status", changedStatus),
                    ("action", Name),
                    ("operation_id", run.Id)).ConfigureAwait(false);
                if (changed == 1)
                    await more().ConfigureAwait(false);
                return changed == 1;
            },
            cancellationToken).ConfigureAwait(false);
    }

    protected static TenancyException Refuse(ChangeCellInput input, CellRow? cell) =>
        new($"Cell '{input.Name}' was {input.Status} when this operation started, and now it is {cell?.Status ?? "removed"}. Look at it with 'cell:list'.");

    /// <summary>Changes the cell and the revision in one transaction, or returns null when there was nothing to change.</summary>
    private static Task<Guid?> RaiseAsync(OperationRun run, Func<Task<bool>> change, CancellationToken cancellationToken) =>
        run.Session.TransactionAsync<Guid?>(
            async () => await change().ConfigureAwait(false) ? await CellRouting.RaiseAsync(run.Session, cancellationToken).ConfigureAwait(false) : null,
            cancellationToken);
}

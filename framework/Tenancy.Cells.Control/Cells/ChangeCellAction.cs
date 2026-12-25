using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>What <c>cell:drain</c> and <c>cell:retire</c> have in common.</summary>
/// <param name="name">The name of the action.</param>
/// <param name="changedStatus">The status that the action sets.</param>
/// <param name="central">The central database.</param>
internal abstract class ChangeCellAction(string name, string changedStatus, ControlDatabase central)
    : OperationAction<ChangeCellInput>(name, CellInputJson.Default.ChangeCellInput)
{
    protected ControlDatabase Central => central;

    /// <summary>Reads the cell before the first change, or returns null when it was removed.</summary>
    protected async Task<CellRow?> FindAsync(ChangeCellInput input, CancellationToken cancellationToken) =>
        (await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false)).Find(cell => cell.Id == input.Id);

    /// <summary>Runs one statement for the row of the cell, and raises the revision when it changed the row.</summary>
    protected static Task<bool> ChangeAsync(
        string sql, OperationRun run, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        run.Session.TransactionAsync(async () =>
        {
            if (await run.Session.Sql.ExecuteAsync(sql, cancellationToken, parameters).ConfigureAwait(false) == 0)
                return false;
            await CellRouting.RaiseAsync(run.Session, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Gives the cell the status back that the operator saw, unless a later operation of the same kind finished.</summary>
    protected async Task RestoreAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"make cell '{input.Name}' {input.Status} again", cancellationToken).ConfigureAwait(false);
        await ChangeAsync(
            "restore_cell_status",
            run,
            cancellationToken,
            ("id", input.Id),
            ("status", input.Status),
            ("changed_status", changedStatus),
            ("action", Name),
            ("operation_id", run.Id)).ConfigureAwait(false);
    }

    protected static TenancyException Refuse(ChangeCellInput input, CellRow? cell) =>
        new($"Cell '{input.Name}' was {input.Status} when this operation started, and now it is {cell?.Status ?? "removed"}. Look at it with 'cell:list'.");
}

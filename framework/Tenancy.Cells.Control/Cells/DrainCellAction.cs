using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Stops new tenants and moves into a cell. It still serves the tenants that it has.</summary>
internal sealed class DrainCellAction(ControlDatabase central, TimeProvider time) : ChangeCellAction("cell.drain", CellStatus.Draining, central, time)
{
    protected override async Task ApplyAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var cell = await FindAsync(input, cancellationToken).ConfigureAwait(false);
        if (cell is null || (cell.Status != CellStatus.Draining && (cell.Status, input.Status) != (CellStatus.Active, CellStatus.Active)))
            throw Refuse(input, cell);
        await run.StepAsync($"stop new tenants for cell '{input.Name}'", cancellationToken).ConfigureAwait(false);
        var revision = await ChangeAsync(cell, "drain_cell", run, cancellationToken).ConfigureAwait(false);
        await WaitForRoutersAsync(input.Name, revision, run, cancellationToken).ConfigureAwait(false);
    }

    protected override Task UndoAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken) =>
        input.Status == CellStatus.Active ? RestoreAsync(input, static () => Task.CompletedTask, run, cancellationToken) : Task.CompletedTask;
}

using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Stops new tenants and moves into a cell. It still serves the tenants that it has.</summary>
internal sealed class DrainCellAction(ControlDatabase central) : ChangeCellAction("cell.drain", CellStatus.Draining, central)
{
    protected override async Task RunAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var cell = await FindAsync(input, cancellationToken).ConfigureAwait(false);
        if (cell is { Status: CellStatus.Draining })
        {
            run.Output.Line($"  Cell '{input.Name}' is draining.");
            return;
        }

        if (cell is not { Status: CellStatus.Active } || input.Status != CellStatus.Active)
            throw Refuse(input, cell);
        await run.StepAsync($"stop new tenants for cell '{input.Name}'", cancellationToken).ConfigureAwait(false);
        if (!await ChangeAsync("drain_cell", run, cancellationToken, ("id", input.Id)).ConfigureAwait(false))
            throw new NothingLeftClosedException($"Cell '{input.Name}' changed at the same moment. Look at it with 'cell:list'.");
    }

    protected override Task CancelAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken) =>
        input.Status == CellStatus.Active ? RestoreAsync(input, run, cancellationToken) : Task.CompletedTask;
}

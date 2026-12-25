using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Ends an empty cell. It blocks the login and keeps the row, but it removes both when the cell never became active.</summary>
internal sealed class RetireCellAction(ControlDatabase central, CellLogins logins, CellRemoval removal)
    : ChangeCellAction("cell.retire", CellStatus.Retired, central)
{
    protected override async Task RunAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var cell = await FindAsync(input, cancellationToken).ConfigureAwait(false);
        if (input.Status == CellStatus.Creating)
        {
            if (cell is { Status: CellStatus.Creating })
                await removal.RunAsync(cell, CellLogins.NameOf(cell), cell.DatabaseServer, run, cancellationToken).ConfigureAwait(false);
            else if (cell is not null)
                throw Refuse(input, cell);
            return;
        }

        if (cell is null || (cell.Status != input.Status && cell.Status != CellStatus.Retired))
            throw Refuse(input, cell);
        if (cell.Status != CellStatus.Retired)
            await CloseAsync(input, cell, run, cancellationToken).ConfigureAwait(false);
        await logins.BlockAsync(run, cell.DatabaseServer, CellLogins.NameOf(cell), cancellationToken).ConfigureAwait(false);
    }

    protected override async Task CancelAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        if (await FindAsync(input, cancellationToken).ConfigureAwait(false) is null)
            throw new TenancyException($"Cell '{input.Name}' is already removed, so there is no way back. Finish this operation with 'operation:retry {run.Id}'.");
        if (input.Status is CellStatus.Creating or CellStatus.Retired)
            return;
        await RestoreAsync(input, run, cancellationToken).ConfigureAwait(false);
        if (await FindAsync(input, cancellationToken).ConfigureAwait(false) is { } cell && cell.Status != CellStatus.Retired)
            await logins.OpenAsync(run, cell.DatabaseServer, CellLogins.NameOf(cell), cancellationToken).ConfigureAwait(false);
    }

    private async Task CloseAsync(ChangeCellInput input, CellRow cell, OperationRun run, CancellationToken cancellationToken)
    {
        var use = await CellUse.ReadAsync(Central.Sql, cell, cancellationToken).ConfigureAwait(false);
        if (use.FindReason() is { } reason)
            throw new TenancyException($"Cell '{input.Name}' still has {reason}.");
        await run.StepAsync($"retire cell '{input.Name}'", cancellationToken).ConfigureAwait(false);
        if (!await ChangeAsync("retire_cell", run, cancellationToken, ("id", input.Id), ("name", input.Name), ("status", input.Status)).ConfigureAwait(false))
            throw new NothingLeftClosedException($"Cell '{input.Name}' got a tenant, a move or a job at the same moment. Look at it with 'cell:list'.");
    }
}

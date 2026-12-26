using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Ends an empty cell. It blocks the login and keeps the row, but it removes both when the cell never became active.</summary>
internal sealed class RetireCellAction(ControlDatabase central, CellLogins logins, CellRemoval removal, TimeProvider time)
    : ChangeCellAction("cell.retire", CellStatus.Retired, central, time)
{
    protected override async Task ApplyAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var cell = await FindAsync(input, cancellationToken).ConfigureAwait(false);
        if (cell is null && input.Status == CellStatus.Creating)
            return;
        if (cell is null || (cell.Status != input.Status && (cell.Status != CellStatus.Retired || input.Status == CellStatus.Creating)))
            throw Refuse(input, cell);
        if (cell.Status == CellStatus.Creating)
            await removal.RunAsync(cell, ServerOf(input, cell), run, cancellationToken).ConfigureAwait(false);
        else
            await RetireAsync(cell, ServerOf(input, cell), run, cancellationToken).ConfigureAwait(false);
        if (input.ServerGone && cell.DatabaseServer is { } server)
            run.Output.Warn($"Nothing changed on server '{server}'. If it ever comes back, run this on it first: alter role {CellLogins.NameOf(cell)} nologin");
    }

    protected override async Task UndoAsync(ChangeCellInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var cell = await FindAsync(input, cancellationToken).ConfigureAwait(false)
            ?? throw new TenancyException($"Cell '{input.Name}' is already removed, so there is no way back. Finish this operation with 'operation:retry {run.Id}'.");
        if (input.Status is CellStatus.Creating or CellStatus.Retired)
            return;
        var (server, login) = (ServerOf(input, cell), CellLogins.NameOf(cell));
        await logins.CheckAsync(cell.Name, server, login, cancellationToken).ConfigureAwait(false);
        await RestoreAsync(input, () => logins.OpenAsync(run, server, login, cancellationToken), run, cancellationToken).ConfigureAwait(false);
    }

    private async Task RetireAsync(CellRow cell, string? server, OperationRun run, CancellationToken cancellationToken)
    {
        var use = await CellUse.ReadAsync(Central.Sql, cell, cancellationToken).ConfigureAwait(false);
        if (cell.Status != CellStatus.Retired && use.FindReason() is { } reason)
            throw new TenancyException($"Cell '{cell.Name}' still has {reason}.");
        var login = CellLogins.NameOf(cell);
        await logins.CheckAsync(cell.Name, server, login, cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"retire cell '{cell.Name}'", cancellationToken).ConfigureAwait(false);
        var revision = await ChangeAsync(cell, "retire_cell", run, cancellationToken).ConfigureAwait(false);
        await logins.BlockAsync(run, server, login, cancellationToken).ConfigureAwait(false);
        use.WarnOfProcesses(run.Output);
        await WaitForRoutersAsync(cell.Name, revision, run, cancellationToken).ConfigureAwait(false);
    }

    private static string? ServerOf(ChangeCellInput input, CellRow cell) => input.ServerGone ? null : cell.DatabaseServer;
}

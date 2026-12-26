using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>
/// Moves a tenant to another cell. Before the switch every failure goes back, and after it the move only goes forward.
/// The row of the move says on which side it is, so each decision reads this row first, on the connection that has the lock.
/// A run never continues the copy of an earlier run. It goes back, and the next run starts a new move with a new ID.
/// </summary>
internal sealed class MoveTenantAction(ControlDatabase central, ForwardRoute forward, BackRoute back, TimeProvider time)
    : OperationAction<MoveTenantInput>("tenant.move", MoveJson.Default.MoveTenantInput)
{
    /// <summary>A tenant that stays closed is worse than a process that reads the routing a little later.</summary>
    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(30);

    protected override async Task RunAsync(MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var route = RouteOf(input);
        var move = await MoveRow.FindAsync(central.Sql, run.Id, cancellationToken).ConfigureAwait(false);
        switch (move?.State)
        {
            case null:
                await StartAsync(route, input, run, cancellationToken).ConfigureAwait(false);
                break;
            case MoveState.Switched:
                await FinishAsync(move, route, input, run, cancellationToken).ConfigureAwait(false);
                break;
            case MoveState.Done:
                run.Output.Line($"  Tenant '{move.Code}' already moved at {MoveRow.Format(move.SwitchedAt)}.");
                await route.CleanAsync(move, run, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw await ReturnAsync(move, route, "An earlier run of this move was interrupted.", run, cancellationToken).ConfigureAwait(false);
        }
    }

    protected override async Task CancelAsync(MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var route = RouteOf(input);
        var move = await MoveRow.FindAsync(run.Session.Sql, run.Id, cancellationToken).ConfigureAwait(false);
        if (move is null)
            return;
        if (move.State is not (MoveState.Switched or MoveState.Done))
        {
            await UndoAsync(move, route, "The operator cancelled the move.", run, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (move.State == MoveState.Switched)
            await FinishAsync(move, route, input, run, cancellationToken).ConfigureAwait(false);
        else
            await route.CleanAsync(move, run, cancellationToken).ConfigureAwait(false);
        throw new NothingLeftClosedException(
            $"Tenant '{move.Code}' was already in cell '{input.Cell}', so the move is complete and not cancelled. End the operation with 'operation:retry {run.Id}'.");
    }

    private MoveRoute RouteOf(MoveTenantInput input) => input.IsBack ? back : forward;

    private async Task StartAsync(MoveRoute route, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        MoveRow move = null!;
        // Without a row of this operation nothing is closed, also after an earlier run.
        await IdleCell.RunAsync(central, async () => move = await route.CheckAsync(input, run, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        try
        {
            await CloseAsync(move, input, run, cancellationToken).ConfigureAwait(false);
            await route.PrepareAsync(move, input, run, cancellationToken).ConfigureAwait(false);
            await run.StepAsync($"give tenant '{move.Code}' to cell '{input.Cell}'", cancellationToken).ConfigureAwait(false);
            await MoveChanges.SwitchAsync(run.Session, move, input, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !run.Session.IsLost)
        {
            var reason = central.Explain(error);
            if (reason is null)
                run.Output.Error(error.ToString());
            reason ??= $"The move failed with {error.GetType().Name}. The process that ran it printed the details.";
            // The error can come after the server already did the switch.
            var current = await MoveRow.FindAsync(run.Session.Sql, run.Id, cancellationToken).ConfigureAwait(false);
            if (current?.State != MoveState.Switched)
                throw current is null ? new NothingLeftClosedException(reason) : await ReturnAsync(current, route, reason, run, cancellationToken).ConfigureAwait(false);
        }

        await FinishAsync(move, route, input, run, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Closes the tenant, and waits until the old cell has no work for it any more.</summary>
    private async Task CloseAsync(MoveRow move, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"close tenant '{move.Code}' for move {move.Id}", cancellationToken).ConfigureAwait(false);
        var revision = await MoveChanges.CloseAsync(run.Session, run.Id, move, cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"wait until the cell that serves tenant '{move.Code}' has no work for it", cancellationToken).ConfigureAwait(false);
        var open = await ProcessWait.ForTenantAsync(
            run, move.SourceCell, move.Tenant, revision, TimeSpan.FromSeconds(input.DrainSeconds), time, cancellationToken).ConfigureAwait(false);
        if (open.Count > 0)
            throw new TenancyException($"The work for the tenant did not end in {input.DrainSeconds} seconds in: {string.Join(", ", open.Select(static process => process.Label))}. Try again later, or give it more time with --drain-limit.");
        await run.Session.Sql.ExecuteAsync("start_copying", cancellationToken, ("id", move.Id)).ConfigureAwait(false);
    }

    /// <summary>Goes forward from the switch, and never tells the operator that there is a way back.</summary>
    private async Task FinishAsync(MoveRow move, MoveRoute route, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        try
        {
            await OpenAsync(move, route, input, run, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !run.Session.IsLost && central.Explain(error) is { } reason)
        {
            throw new TenancyException(
                $"{reason} Tenant '{move.Code}' already belongs to cell '{input.Cell}', but perhaps it is still closed. The move only goes forward now, so continue with 'operation:retry {run.Id}'.", error);
        }

        await route.CleanAsync(move, run, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The database belongs to its new cell before the first request arrives there.</summary>
    private async Task OpenAsync(MoveRow move, MoveRoute route, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"open database '{move.TargetDatabase}' for cell '{input.Cell}'", cancellationToken).ConfigureAwait(false);
        await route.TakeAsync(move, input, run, cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"wait until cell '{input.Cell}' and the routers know the tenant", cancellationToken).ConfigureAwait(false);
        var revision = await run.Session.TransactionAsync(() => CellRouting.RaiseAsync(run.Session, cancellationToken), cancellationToken).ConfigureAwait(false);
        var late = await ProcessWait.ForTenantAsync(run, move.TargetCell, move.Tenant, revision, OpenLimit, time, cancellationToken).ConfigureAwait(false);
        var routers = await ProcessWait.ForRevisionAsync(run, null, revision, OpenLimit, time, cancellationToken).ConfigureAwait(false);
        foreach (var process in late.Concat(routers))
            run.Output.Warn($"{process.Label} does not know the new cell of the tenant yet. The tenant opens anyway, and this process refuses it until then.");
        await run.StepAsync($"open tenant '{move.Code}' in cell '{input.Cell}'", cancellationToken).ConfigureAwait(false);
        await MoveChanges.OpenAsync(run.Session, move, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Goes back, and returns the refusal that ends the run.</summary>
    private async Task<NothingLeftClosedException> ReturnAsync(MoveRow move, MoveRoute route, string reason, OperationRun run, CancellationToken cancellationToken)
    {
        run.Output.Error(reason);
        await UndoAsync(move, route, reason, run, cancellationToken).ConfigureAwait(false);
        return new NothingLeftClosedException($"{reason} Tenant '{move.Code}' did not move, and works again. The same command starts a new move.");
    }

    private async Task UndoAsync(MoveRow move, MoveRoute route, string reason, OperationRun run, CancellationToken cancellationToken)
    {
        try
        {
            await run.StepAsync($"go back to database '{move.SourceDatabase}'", cancellationToken).ConfigureAwait(false);
            await route.UndoAsync(move, cancellationToken).ConfigureAwait(false);
            await run.StepAsync($"open tenant '{move.Code}' again", cancellationToken).ConfigureAwait(false);
            await MoveChanges.RevertAsync(run.Session, move, reason, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !run.Session.IsLost && central.Explain(error) is { } problem)
        {
            throw new TenancyException($"{problem} Tenant '{move.Code}' is still closed, because the move could not go back.", error);
        }
    }
}

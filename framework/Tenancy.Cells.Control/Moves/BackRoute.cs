using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>
/// Brings a tenant back to the old database of its last move, and loses every change since then.
/// The old database opens only after the switch. <see cref="ITenantDatabaseCopy.OpenAsync"/> ends the finished move for ever,
/// so before the switch it would leave two open databases, and a second way back would be impossible.
/// </summary>
internal sealed class BackRoute(ControlDatabase central, MoveCheck check, MoveDatabases databases, ITenantDatabaseCopy copy) : MoveRoute
{
    /// <summary>
    /// Does not ask the cell that the tenant leaves for its processes, because perhaps it does not work at all.
    /// Its server and its login must work, because otherwise nobody could close its database, or open it again.
    /// </summary>
    internal override async Task<MoveRow> CheckAsync(MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var tenant = await MovingTenant.GetAsync(central.Sql, input.Tenant, cancellationToken).ConfigureAwait(false);
        var finished = (await MoveRow.ListFinishedAsync(central.Sql, input.Tenant, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (finished is null || finished.Id != input.Last)
            throw new TenancyException($"Move {input.Last} is not the last move of tenant '{tenant.Code}' any more, so there is no way back from it.");
        var cell = await CellRow.GetAsync(central.Sql, input.Cell, cancellationToken).ConfigureAwait(false);
        await check.RequireReadyAsync(cell, cancellationToken).ConfigureAwait(false);
        await check.RequireOldKeysAsync(finished.Id, cell, cancellationToken).ConfigureAwait(false);
        if (!await databases.ExistsAsync(finished.SourceServer, finished.SourceDatabase, cancellationToken).ConfigureAwait(false))
            throw new TenancyException($"The old database '{finished.SourceDatabase}' of tenant '{tenant.Code}' does not exist any more, so there is no way back.");
        var move = new MoveRow(
            Guid.CreateVersion7(), tenant.Id, tenant.Code, finished.TargetCell, finished.SourceCell,
            finished.TargetDatabase, finished.SourceDatabase, finished.TargetServer, finished.SourceServer, IsBack: true);
        await copy.CheckFenceAsync(await databases.OfAsync(move, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return move;
    }

    internal override async Task PrepareAsync(MoveRow move, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        await run.StepAsync($"close database '{move.SourceDatabase}'", cancellationToken).ConfigureAwait(false);
        await copy.FenceAsync(await databases.OfAsync(move, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        await run.StepAsync($"copy the revocations to database '{move.TargetDatabase}'", cancellationToken).ConfigureAwait(false);
        await copy.CopyRevocationsAsync(
            await databases.OfAsync(FinishedOf(move, input), cancellationToken).ConfigureAwait(false), move.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Only opens the source. The other database is the old one of the tenant and no copy, so nothing may delete it.</summary>
    internal override async Task UndoAsync(MoveRow move, CancellationToken cancellationToken) =>
        await copy.OpenAsync(await databases.OfAsync(move, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    internal override async Task TakeAsync(MoveRow move, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var finished = await databases.OfAsync(FinishedOf(move, input), cancellationToken).ConfigureAwait(false);
        await copy.OpenAsync(finished, cancellationToken).ConfigureAwait(false);
        try
        {
            await WarnOfMissingMigrationsAsync(move, input, finished.Source, run, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && central.Explain(error) is { } reason)
        {
            run.Output.Warn($"Nobody knows whether database '{move.TargetDatabase}' has all migrations of cell '{input.Cell}': {reason} Run 'tenant:migrate:status --tenant={move.Code}' in this cell.");
        }
    }

    internal override async Task CleanAsync(MoveRow move, OperationRun run, CancellationToken cancellationToken)
    {
        try
        {
            await run.StepAsync($"delete database '{move.SourceDatabase}'", cancellationToken).ConfigureAwait(false);
            await copy.DropSourceAsync(await databases.OfAsync(move, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !run.Session.IsLost && central.Explain(error) is { } reason)
        {
            throw new NothingLeftClosedException(
                $"Tenant '{move.Code}' works again, but its newer database '{move.SourceDatabase}' is not deleted: {reason} Delete it with 'operation:retry {run.Id}'.");
        }
    }

    /// <summary>
    /// The old cell can have switched to a version with new migrations since the move, and <c>tenant:migrate</c> only reaches the tenants of a cell.
    /// Nobody can read the database before it is open, and then the switch already happened. So this only tells the operator what to do.
    /// </summary>
    private async Task WarnOfMissingMigrationsAsync(MoveRow move, MoveTenantInput input, TenantDatabase old, OperationRun run, CancellationToken cancellationToken)
    {
        var cell = await CellRow.GetAsync(central.Sql, input.Cell, cancellationToken).ConfigureAwait(false);
        var applied = await databases.ReadMigrationsAsync(old, cancellationToken).ConfigureAwait(false);
        var missing = MoveCheck.Describe(cell).Migrations.Tenant.Select(static migration => migration.Name)
            .Except(applied.Select(static migration => migration.Name), StringComparer.Ordinal).Count();
        if (missing > 0)
            run.Output.Warn($"Database '{old.Name}' does not have {missing} of the migrations of version {cell.Version} in cell '{cell.Name}'. Run 'tenant:migrate --tenant={move.Code}' in this cell as soon as the tenant is open.");
    }

    /// <summary>Gets the finished move, which has the same databases in the other direction.</summary>
    private static MoveRow FinishedOf(MoveRow back, MoveTenantInput input) => back with
    {
        Id = input.Last!.Value,
        SourceCell = back.TargetCell,
        TargetCell = back.SourceCell,
        SourceDatabase = back.TargetDatabase,
        TargetDatabase = back.SourceDatabase,
        SourceServer = back.TargetServer,
        TargetServer = back.SourceServer,
        IsBack = false,
    };
}

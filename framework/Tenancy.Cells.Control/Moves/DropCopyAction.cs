using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>Deletes the old databases of finished moves. The tenant works in another database all the time, so a failure closes nothing.</summary>
internal sealed class DropCopyAction(ControlDatabase central, MoveDatabases databases, ITenantDatabaseCopy copy)
    : OperationAction<DropCopyInput>("tenant.drop-copy", MoveJson.Default.DropCopyInput)
{
    protected override Task RunAsync(DropCopyInput input, OperationRun run, CancellationToken cancellationToken) => IdleCell.RunAsync(central, async () =>
    {
        foreach (var move in await FindAsync(input, cancellationToken).ConfigureAwait(false))
            await DropAsync(move, input, run, cancellationToken).ConfigureAwait(false);
    });

    /// <summary>A deletion that began has no way back, because its database can already be half gone. So this finishes it, and starts no other one.</summary>
    protected override Task CancelAsync(DropCopyInput input, OperationRun run, CancellationToken cancellationToken) => IdleCell.RunAsync(central, async () =>
    {
        foreach (var move in await FindAsync(input, cancellationToken).ConfigureAwait(false))
        {
            if (!await databases.ExistsAsync(move.SourceServer, move.SourceDatabase, cancellationToken).ConfigureAwait(false))
                await DropAsync(move, input, run, cancellationToken).ConfigureAwait(false);
        }
    });

    private async Task<List<MoveRow>> FindAsync(DropCopyInput input, CancellationToken cancellationToken)
    {
        var moves = (await MoveRow.ListFinishedAsync(central.Sql, input.Tenant, cancellationToken).ConfigureAwait(false)).FindAll(move => input.Moves.Contains(move.Id));
        return moves.Count == input.Moves.Count && moves.TrueForAll(static move => move is { IsOld: true, IsSourceInUse: false })
            ? moves
            : throw new TenancyException($"Tenant '{input.Tenant}' uses one of these databases again, or its move ended less than 7 days ago.");
    }

    private async Task DropAsync(MoveRow move, DropCopyInput input, OperationRun run, CancellationToken cancellationToken)
    {
        var tenant = await MovingTenant.GetAsync(central.Sql, input.Tenant, cancellationToken).ConfigureAwait(false);
        var cell = (await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false)).Single(cell => cell.Id == tenant.Cell);
        // After a later move, the tenant does not use the target of this one any more. What counts is that it has a database now.
        var current = move with { TargetCell = cell.Id, TargetDatabase = tenant.Database, TargetServer = cell.DatabaseServer };
        await run.StepAsync($"delete database '{move.SourceDatabase}'", cancellationToken).ConfigureAwait(false);
        await copy.DropSourceAsync(await databases.OfAsync(current, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }
}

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
    protected override Task RunAsync(DropCopyInput input, OperationRun run, CancellationToken cancellationToken) =>
        ForEachAsync(input, run, move => DropAsync(move, input, run, cancellationToken), cancellationToken);

    /// <summary>A deletion that began has no way back, because its database can already be half gone. So this finishes it, and starts no other one.</summary>
    protected override Task CancelAsync(DropCopyInput input, OperationRun run, CancellationToken cancellationToken) => ForEachAsync(input, run, async move =>
    {
        if (!await databases.ExistsAsync(move.SourceServer, move.SourceDatabase, cancellationToken).ConfigureAwait(false))
            await DropAsync(move, input, run, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    /// <summary>
    /// Does the work for every move, also after one of them failed, and reports all failures at the end.
    /// The deletion itself refuses a database that the tenant uses, or that a later move closed.
    /// </summary>
    private Task ForEachAsync(DropCopyInput input, OperationRun run, Func<MoveRow, Task> work, CancellationToken cancellationToken) => IdleCell.RunAsync(central, async () =>
    {
        List<string> problems = [];
        foreach (var move in (await MoveRow.ListFinishedAsync(central.Sql, input.Tenant, cancellationToken).ConfigureAwait(false)).FindAll(move => input.Moves.Contains(move.Id)))
        {
            try
            {
                await work(move).ConfigureAwait(false);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested && !run.Session.IsLost && central.Explain(error) is { } reason)
            {
                problems.Add($"Database '{move.SourceDatabase}' is not deleted: {reason}");
            }
        }

        if (problems.Count > 0)
            throw new TenancyException(string.Join(Environment.NewLine, problems));
    });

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

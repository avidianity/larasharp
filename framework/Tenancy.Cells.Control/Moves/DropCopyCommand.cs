using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Moves;

[CommandSignature("tenant:drop-copy {tenant}", "Delete the old databases of the moves of a tenant that ended at least 7 days ago.")]
internal sealed class DropCopyCommand(ControlDatabase central, OperationConsole operations, MoveDatabases databases, DropCopyAction action) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var tenant = context.Argument("tenant")!;
        List<MoveRow> copies = [];
        foreach (var move in await MoveRow.ListFinishedAsync(Central.Sql, tenant, context.CancellationToken).ConfigureAwait(false))
        {
            if (!move.IsSourceInUse && await databases.ExistsAsync(move.SourceServer, move.SourceDatabase, context.CancellationToken).ConfigureAwait(false))
                copies.Add(move);
        }

        foreach (var move in copies.Where(static move => !move.IsOld))
            context.Output.Warn($"Database '{move.SourceDatabase}' stays until {MoveRow.Format(move.FinishedAt?.AddDays(7))}, because the move away from it ended at {MoveRow.Format(move.FinishedAt)}.");
        Guid[] old = [.. copies.Where(static move => move.IsOld).Select(static move => move.Id).Order()];
        if (old.Length > 0)
            return await operations.RunAsync(context, action, new DropCopyInput(tenant, old)).ConfigureAwait(false);
        context.Output.Error($"Tenant '{tenant}' has no old database that can be deleted now.");
        return CommandExitCodes.Failure;
    }
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Runs an action for the cell that has the given name at this moment.</summary>
internal abstract class ChangeCellCommand(ControlDatabase central, OperationConsole operations, ChangeCellAction action) : ControlCommand(central)
{
    protected sealed override async Task<int> RunAsync(ConsoleContext context)
    {
        var cell = await CellRow.GetAsync(Central.Sql, context.Argument("name")!, context.CancellationToken).ConfigureAwait(false);
        return await operations.RunAsync(context, action, new ChangeCellInput(cell.Id, cell.Name, cell.Status, context.HasOption("server-gone"))).ConfigureAwait(false);
    }
}

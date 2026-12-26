using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Deploys;

[CommandSignature(
    "cell:switch {name} {--version=} {--url=} {--description=}",
    "Send the requests of a cell to the processes of another version, and wait until the old ones may stop.")]
internal sealed class CellSwitchCommand(ControlDatabase central, OperationConsole operations, SwitchCellAction action) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        if (context.Option("version") is not { Length: > 0 } version
            || context.Option("url") is not { Length: > 0 } url
            || context.Option("description") is not { Length: > 0 } file)
        {
            throw new TenancyException(
                "Set --version to the new version, --url to the address of its web processes, and --description to the file with the output of its 'cell:describe'.");
        }

        var description = await ApplicationDescription.ReadFileAsync(file, context.CancellationToken).ConfigureAwait(false);
        var cell = await CellRow.GetAsync(Central.Sql, context.Argument("name")!, context.CancellationToken).ConfigureAwait(false);
        var input = new SwitchCellInput(cell.Id, cell.Name, version, url, description.WriteWithoutSql());
        input.Check(description.Version);
        return await operations.RunAsync(context, action, input).ConfigureAwait(false);
    }
}

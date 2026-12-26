using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

[CommandSignature(
    "cell:create {name} {--url=} {--description=} {--server=} {--unnamed-stopped}",
    "Create a cell with its database login, wait for its first processes, and open it.")]
internal sealed class CellCreateCommand(ControlDatabase central, OperationConsole operations, CreateCellAction action, CellServers servers) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        if (context.Option("url") is not { Length: > 0 } url || context.Option("description") is not { Length: > 0 } file)
            throw new TenancyException("Set --url to the address of the web processes, and --description to the file with the output of 'cell:describe'.");
        var description = await ApplicationDescription.ReadFileAsync(file, context.CancellationToken).ConfigureAwait(false);
        var input = new CreateCellInput(
            context.Argument("name")!,
            CellAddress.Normalize(url),
            servers.Normalize(context.Option("server")),
            description.WriteWithoutSql(),
            context.HasOption("unnamed-stopped"));

        // The input goes to a table, so a login in the address of the server must be refused before that.
        input.Check();
        return await operations.RunAsync(context, action, input).ConfigureAwait(false);
    }
}

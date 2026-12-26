using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Tenants;

[CommandSignature(
    "tenant:create {code} {--cell=} {--name=} {--hostname=*} {--time-zone=}",
    "Assign a new tenant to a cell and create its empty database. The cell then finishes it.")]
internal sealed class NewTenantCommand(ControlDatabase central, OperationConsole operations, NewTenantAction action) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        if (context.Option("cell") is not { Length: > 0 } cell)
        {
            context.Output.Error("Name the cell that will serve the tenant with --cell=<name>.");
            return CommandExitCodes.Invalid;
        }

        var code = context.Argument("code")!;
        return await operations.RunAsync(context, action, new NewTenantInput(
            cell,
            code,
            context.Option("name") ?? code,
            context.Option("time-zone") ?? "UTC",
            [.. context.OptionsOf("hostname").Select(static hostname => hostname.Contains(':', StringComparison.Ordinal) ? hostname : TenantHostname.TryNormalize(hostname) ?? hostname)])).ConfigureAwait(false);
    }
}

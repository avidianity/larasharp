using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Operations;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "The container creates it.")]
[CommandSignature("test:drain {cell}", "Start the action of the test.")]
internal sealed class DrainCommand(ControlDatabase central, OperationConsole operations, DrainAction action) : ControlCommand(central)
{
    protected override Task<int> RunAsync(ConsoleContext context) =>
        operations.RunAsync(context, action, new DrainInput(context.Argument("cell")!));
}

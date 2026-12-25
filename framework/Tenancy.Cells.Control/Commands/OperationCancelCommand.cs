using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("operation:cancel {id}", "Give up an operation, and undo what it did.")]
internal sealed class OperationCancelCommand(CentralDatabase central, OperationConsole operations) : ControlCommand(central)
{
    protected override Task<int> RunAsync(ConsoleContext context) => operations.CancelAsync(context, OperationId.Read(context));
}

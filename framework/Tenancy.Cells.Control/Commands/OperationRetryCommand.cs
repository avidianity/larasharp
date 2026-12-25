using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("operation:retry {id}", "Run a failed operation again, or follow one that is not finished.")]
internal sealed class OperationRetryCommand(CentralDatabase central, OperationConsole operations) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var id = OperationId.Read(context);
        await new OperationTable(Central.Sql).RetryAsync(id, mayTurnAround: true, context.CancellationToken).ConfigureAwait(false);
        return await operations.FollowAsync(context, id).ConfigureAwait(false);
    }
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("operation:retry {id}", "Run a failed operation again, or follow one that is not finished.")]
internal sealed class OperationRetryCommand(CentralDatabase central, OperationConsole operations) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        if (!Guid.TryParse(context.Argument("id"), out var id))
            throw new TenancyException("The id of an operation looks like 0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10. The command that started it printed the id.");
        await new OperationTable(Central.Sql).RetryAsync(id, context.CancellationToken).ConfigureAwait(false);
        return await operations.FollowAsync(context, id).ConfigureAwait(false);
    }
}

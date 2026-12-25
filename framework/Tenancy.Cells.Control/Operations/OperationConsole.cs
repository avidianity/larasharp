using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>Runs an operation for a command, or follows the process that already runs it.</summary>
internal sealed class OperationConsole(CentralDatabase central, OperationWorker worker, TimeProvider time)
{
    /// <summary>Writes the operation, waits for its end, and returns the exit code of the command.</summary>
    internal async Task<int> RunAsync<TInput>(ConsoleContext context, OperationAction<TInput> action, TInput input)
        where TInput : class
    {
        var id = await new OperationTable(central.Sql).SubmitAsync(action.Name, action.Write(input), context.CancellationToken).ConfigureAwait(false);
        return await FollowAsync(context, id).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for the end of an operation, and does its work when no other process does.
    /// Older operations run first, so this process can also run them.
    /// </summary>
    internal async Task<int> FollowAsync(ConsoleContext context, Guid id)
    {
        var table = new OperationTable(central.Sql);
        while (true)
        {
            var operation = await table.FindAsync(id, context.CancellationToken).ConfigureAwait(false)
                ?? throw new TenancyException($"There is no operation '{id}'.");
            if (operation.IsDone)
            {
                context.Output.Info($"{operation.Action} {id} is done.");
                return CommandExitCodes.Success;
            }

            if (operation.IsFailed)
            {
                context.Output.Error($"{operation.Action} {id} failed: {operation.Error}");
                return CommandExitCodes.Failure;
            }

            if (!await worker.TryRunNextAsync(context.Output, context.CancellationToken).ConfigureAwait(false))
                await Task.Delay(OperationWorker.Pause, time, context.CancellationToken).ConfigureAwait(false);
        }
    }
}

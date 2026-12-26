using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Operations;

/// <summary>Runs an operation for a command, or follows the process that already runs it.</summary>
internal sealed class OperationConsole(ControlDatabase central, OperationWorker worker, TimeProvider time)
{
    /// <summary>Writes the operation, waits for its end, and returns the exit code of the command.</summary>
    internal async Task<int> RunAsync<TInput>(ConsoleContext context, OperationAction<TInput> action, TInput input)
        where TInput : class
    {
        var id = await new OperationTable(central.Sql).SubmitAsync(action.Name, action.Write(input), context.CancellationToken).ConfigureAwait(false);
        return await FollowAsync(context, id).ConfigureAwait(false);
    }

    /// <summary>Waits for the end of an operation, does its work when no other process works, and returns the exit code of the command.</summary>
    internal async Task<int> FollowAsync(ConsoleContext context, Guid id)
    {
        var operation = await WaitAsync(context, id, isUndo: false).ConfigureAwait(false);
        if (operation.IsDone)
        {
            context.Output.Info($"{operation.Action} {id} is done.");
            return CommandExitCodes.Success;
        }

        context.Output.Error(operation.IsUndone ? $"{operation.Action} {id} was cancelled." : FailureOf(operation));
        return CommandExitCodes.Failure;
    }

    /// <summary>Gives an operation up, waits until it is undone, and returns the exit code of the command.</summary>
    internal async Task<int> CancelAsync(ConsoleContext context, Guid id)
    {
        await new OperationTable(central.Sql).CancelAsync(id, context.CancellationToken).ConfigureAwait(false);
        var operation = await WaitAsync(context, id, isUndo: true).ConfigureAwait(false);
        if (operation.IsUndone)
        {
            context.Output.Info($"{operation.Action} {id} is cancelled.");
            return CommandExitCodes.Success;
        }

        context.Output.Error(operation switch
        {
            { IsDone: true } => $"{operation.Action} {id} is already done, so it cannot be cancelled.",
            { IsCancelled: false } => $"Somebody started {operation.Action} {id} again, so it is not cancelled. Run 'operation:cancel {id}' again to give it up.",
            _ => FailureOf(operation),
        });
        return CommandExitCodes.Failure;
    }

    private static string FailureOf(OperationRow operation)
    {
        var failure = $"{operation.Action} {operation.Id} {(operation.IsCancelled ? "could not be cancelled" : "failed")}: {operation.Error}";
        if (operation.IsBroken)
            failure += " It can have left something half done, so no other operation runs now.";
        // A failed operation left nothing closed, but a retry of a cancellation would turn it around.
        return (operation.IsBroken || operation.IsCancelled) && !operation.OnlyGoesForward ? $"{failure} {operation.Choices}" : failure;
    }

    /// <summary>
    /// Returns the operation after its end, or when it must be undone, but somebody started it again. This process runs only this operation, and never one that somebody else started,
    /// because the operator of this command does not know the other one, and perhaps gave it up.
    /// </summary>
    private async Task<OperationRow> WaitAsync(ConsoleContext context, Guid id, bool isUndo)
    {
        var table = new OperationTable(central.Sql);
        var isWaiting = false;
        try
        {
            while (true)
            {
                var operation = await table.FindAsync(id, context.CancellationToken).ConfigureAwait(false)
                    ?? throw new TenancyException($"There is no operation '{id}'.");
                if (operation.HasEnded || (isUndo && !operation.IsCancelled))
                    return operation;
                if (await worker.TryRunAsync(id, isUndo, context.Output, context.CancellationToken).ConfigureAwait(false))
                    continue;
                if (!isWaiting)
                    context.Output.Line($"Operation {id} waits for another control process.");
                isWaiting = true;
                await Task.Delay(OperationWorker.Pause, time, context.CancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            context.Output.Error(isUndo
                ? $"Operation {id} is not undone yet, and 'control:work' would still undo it. Continue with 'operation:cancel {id}'."
                : $"Operation {id} is not finished, and 'control:work' would still run it. Continue it with 'operation:retry {id}', or give it up with 'operation:cancel {id}'.");
            throw;
        }
    }
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:prune-batches {--hours=24}", "Delete finished job batches older than the specified hours.")]
internal sealed class QueuePruneBatchesCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(error => JobCommands.PruneBatchesAsync(
            queue, TimeSpan.FromHours(QueueArguments.Number(arguments, "hours", 0)), output, error, cancellationToken));
}

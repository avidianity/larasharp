using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:prune-failed {--hours=24}", "Delete failed jobs older than the specified hours.")]
internal sealed class QueuePruneFailedCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(JobCommands.PruneFailedAsync(queue, TimeSpan.FromHours(QueueArguments.Number(arguments, "hours", 0)), output, cancellationToken));
}

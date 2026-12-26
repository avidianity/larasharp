using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:flush", "Delete all failed jobs.")]
internal sealed class QueueFlushCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(JobCommands.PruneFailedAsync(queue, null, output, cancellationToken));
}

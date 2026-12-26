using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:failed", "List failed jobs.")]
internal sealed class QueueFailedCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(JobCommands.FailedAsync(queue, output, cancellationToken));
}

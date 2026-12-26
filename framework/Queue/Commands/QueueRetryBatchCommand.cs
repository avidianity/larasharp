using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:retry-batch {id}", "Retry the failed jobs for a batch.")]
internal sealed class QueueRetryBatchCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(error => JobCommands.RetryBatchAsync(queue, arguments.Get("id")!, output, error, cancellationToken));
}

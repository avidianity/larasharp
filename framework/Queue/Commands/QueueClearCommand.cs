using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:clear {connection?} {--queue=}", "Delete all jobs from the specified queue.")]
internal sealed class QueueClearCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(error => JobCommands.ClearAsync(
            queue, arguments.Get("connection"), QueueArguments.OptionalNonEmpty(arguments, "queue"), output, error, cancellationToken));
}

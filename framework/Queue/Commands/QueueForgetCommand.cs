using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:forget {id}", "Delete one failed job.")]
internal sealed class QueueForgetCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var id = arguments.Get("id")!;
        return CommandCheck.SucceedsAsync(error => JobCommands.ForgetAsync(queue, id, output, error, cancellationToken));
    }
}

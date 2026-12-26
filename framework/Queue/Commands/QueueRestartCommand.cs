using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:restart", "Ask workers to finish their current job and exit.", ChecksServers = false)]
internal sealed class QueueRestartCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(JobCommands.RestartAsync(queue, output, cancellationToken));
}

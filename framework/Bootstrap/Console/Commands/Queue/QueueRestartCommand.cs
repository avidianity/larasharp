using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

[CommandSignature("queue:restart", "Ask workers to finish their current job and exit.", ChecksServers = false)]
internal sealed class QueueRestartCommand(string root) : QueueCommand(root)
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.RestartAsync(service, output, token));
}

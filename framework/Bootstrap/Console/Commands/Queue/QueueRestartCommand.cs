using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal sealed class QueueRestartCommand(string root) : QueueCommand(root, "queue:restart")
{
    protected override bool ValidateMultiServer => false;

    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.RestartAsync(service, output, token));
}

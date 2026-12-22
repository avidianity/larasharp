using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal sealed class QueueFailedCommand(string root) : QueueCommand(root, "queue:failed")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.FailedAsync(service, output, token));
}

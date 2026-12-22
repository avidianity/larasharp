using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal sealed class QueueFlushCommand(string root) : QueueCommand(root, "queue:flush")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.PruneFailedAsync(service, null, output, token));
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.App.Console.Commands.Queue;

internal sealed class QueuePruneFailedCommand(string root) : QueueCommand(root, "queue:prune-failed {--hours=24}")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.PruneFailedAsync(service, TimeSpan.FromHours(Number(arguments, "hours", 1)), output, token));
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal sealed class QueuePruneBatchesCommand(string root) : QueueCommand(root, "queue:prune-batches {--hours=24}")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckErrorAsync(error => JobCommands.PruneBatchesAsync(
            service, TimeSpan.FromHours(Number(arguments, "hours", 0)), output, error, token));
}

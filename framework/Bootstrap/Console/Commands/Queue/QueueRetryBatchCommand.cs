using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

[CommandSignature("queue:retry-batch {id}", "Retry the failed jobs for a batch.")]
internal sealed class QueueRetryBatchCommand(string root) : QueueCommand(root)
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckErrorAsync(error => JobCommands.RetryBatchAsync(service, arguments.Get("id")!, output, error, token));
}

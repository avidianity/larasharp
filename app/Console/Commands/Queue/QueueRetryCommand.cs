using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.App.Console.Commands.Queue;

internal sealed class QueueRetryCommand(string root) : QueueCommand(root, "queue:retry {id}")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.RetryAsync(service, [arguments.Get("id")!], output, TextWriter.Null, token));
}

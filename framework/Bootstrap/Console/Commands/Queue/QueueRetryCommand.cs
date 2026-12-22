using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal sealed class QueueRetryCommand(string root) : QueueCommand(root, "queue:retry {id} {more?*} {--queue=}")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token)
    {
        var ids = new[] { arguments.Get("id")! }.Concat(arguments.All("more"))
            .SelectMany(raw => raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
        var queueName = OptionalNonEmpty(arguments, "queue");
        return CheckErrorAsync(error => JobCommands.RetryAsync(service, ids, queueName, output, error, token));
    }
}

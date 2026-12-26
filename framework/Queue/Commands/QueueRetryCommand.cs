using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:retry {id} {more?*} {--queue=}", "Retry failed jobs by ID, queue, or all failed jobs.")]
internal sealed class QueueRetryCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var ids = new[] { arguments.Get("id")! }.Concat(arguments.All("more"))
            .SelectMany(raw => raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
        var queueName = QueueArguments.OptionalNonEmpty(arguments, "queue");
        return CommandCheck.SucceedsAsync(error => JobCommands.RetryAsync(queue, ids, queueName, output, error, cancellationToken));
    }
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature("queue:monitor {queues} {--max=100}", "Monitor the size of the specified queues.")]
internal sealed class QueueMonitorCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var targets = arguments.Get("queues")!
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return CommandCheck.SucceedsAsync(error => JobCommands.MonitorAsync(
            queue, targets, QueueArguments.LongNumber(arguments, "max", 0), output, error, cancellationToken));
    }
}

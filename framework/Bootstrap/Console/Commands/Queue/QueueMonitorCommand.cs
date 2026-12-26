using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

[CommandSignature("queue:monitor {queues} {--max=100}", "Monitor the size of the specified queues.")]
internal sealed class QueueMonitorCommand(string root) : QueueCommand(root)
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token)
    {
        var targets = arguments.Get("queues")!
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return CheckErrorAsync(error => JobCommands.MonitorAsync(
            service, targets, LongNumber(arguments, "max", 0), output, error, token));
    }
}

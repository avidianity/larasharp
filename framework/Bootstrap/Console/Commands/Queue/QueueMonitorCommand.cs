using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal sealed class QueueMonitorCommand(string root) : QueueCommand(root, "queue:monitor {queues} {--max=100}")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token)
    {
        var targets = arguments.Get("queues")!
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return CheckErrorAsync(error => JobCommands.MonitorAsync(
            service, targets, LongNumber(arguments, "max", 0), output, error, token));
    }
}

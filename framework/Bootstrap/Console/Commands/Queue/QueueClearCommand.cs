using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal sealed class QueueClearCommand(string root) : QueueCommand(root, "queue:clear {connection?} {--queue=}")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckErrorAsync(error => JobCommands.ClearAsync(
            service, arguments.Get("connection"), OptionalNonEmpty(arguments, "queue"), output, error, token));
}

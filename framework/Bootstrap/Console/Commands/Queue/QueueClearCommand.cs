using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

[CommandSignature("queue:clear {connection?} {--queue=}", "Delete all jobs from the specified queue.")]
internal sealed class QueueClearCommand(string root) : QueueCommand(root)
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckErrorAsync(error => JobCommands.ClearAsync(
            service, arguments.Get("connection"), OptionalNonEmpty(arguments, "queue"), output, error, token));
}

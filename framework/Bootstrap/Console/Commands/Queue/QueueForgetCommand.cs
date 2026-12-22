using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal sealed class QueueForgetCommand(string root) : QueueCommand(root, "queue:forget {id}")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckErrorAsync(error => JobCommands.ForgetAsync(service, arguments.Get("id")!, output, error, token));
}

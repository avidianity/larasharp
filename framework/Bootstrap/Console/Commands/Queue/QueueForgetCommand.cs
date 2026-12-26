using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

[CommandSignature("queue:forget {id}", "Delete one failed job.")]
internal sealed class QueueForgetCommand(string root) : QueueCommand(root)
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token)
    {
        var id = arguments.Get("id")!;
        return CheckErrorAsync(error => JobCommands.ForgetAsync(service, id, output, error, token));
    }
}

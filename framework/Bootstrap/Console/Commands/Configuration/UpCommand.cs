using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("up", "Bring the application out of maintenance mode.", ChecksServers = false)]
internal sealed class UpCommand(string root) : MaintenanceCommand(root)
{
    internal override async Task HandleAsync(Arguments arguments, ConsoleOutput output, CancellationToken cancellationToken)
    {
        await ChangeAsync(static (mode, token) => mode.DeactivateAsync(token), output.ErrorWriter, cancellationToken).ConfigureAwait(false);
        await output.Writer.WriteLineAsync("Application is now live.".AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

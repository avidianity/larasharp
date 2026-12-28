using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("up", "Bring the application out of maintenance mode.", ChecksServers = false)]
internal sealed class UpCommand(string root) : MaintenanceCommand(root)
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        await ChangeAsync(static (mode, token) => mode.DeactivateAsync(token), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync("Application is now live.".AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

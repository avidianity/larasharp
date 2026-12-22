using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console.Commands.Configuration;

internal sealed class UpCommand(string root) : RuntimeCommand("up")
{
    public override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        new FileMaintenanceMode(root).Deactivate();
        return output.WriteLineAsync("Application is now live.".AsMemory(), cancellationToken);
    }
}

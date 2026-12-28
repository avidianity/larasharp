using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("up", "Bring the application out of maintenance mode.", ChecksServers = false)]
internal sealed class UpCommand(string root) : RuntimeCommand
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = Definition.LoadConfiguration(root, allowSample: true);
        if (string.Equals(options.Get<AppOptions>().MaintenanceDriver, "cache", StringComparison.Ordinal))
        {
            await ConsoleHost.RunAsync(Definition, root, (services, token) =>
            {
                var mode = services.GetRequiredService<IMaintenanceMode>();
                DownCommand.EnsureSharedCacheMaintenance(mode, options.Get<AppOptions>().MultiServer);
                return mode.DeactivateAsync(token);
            }, Declaration, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await new FileMaintenanceMode(root).DeactivateAsync(cancellationToken).ConfigureAwait(false);
        }
        await output.WriteLineAsync("Application is now live.".AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

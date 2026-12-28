using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

internal abstract class MaintenanceCommand(string root) : RuntimeCommand
{
    public sealed override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        HandleAsync(arguments, new ConsoleOutput(output), cancellationToken);

    internal abstract override Task HandleAsync(Arguments arguments, ConsoleOutput output, CancellationToken cancellationToken);

    protected async Task ChangeAsync(Func<IMaintenanceMode, CancellationToken, Task> change, TextWriter error, CancellationToken cancellationToken)
    {
        var options = Definition.LoadConfiguration(root, allowSample: true);
        IServiceCollection? partial = null;
        using var host = ConsoleHost.Build(Definition, root, options, Declaration, services => partial = services);
        var scope = host.Services.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var mode = scope.ServiceProvider.GetRequiredService<IMaintenanceMode>();
        try
        {
            if (mode is CacheMaintenanceMode cache)
                await ChangeCacheAsync(host, options, cache, change, partial is not null, cancellationToken).ConfigureAwait(false);
            else
                await change(mode, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            throw SettingsError.Of("Maintenance storage", "is inaccessible. Check file and directory permissions.");
        }
        if (partial is not null)
        {
            var source = ConfigurationServiceProvider.UsesConfiguredMaintenanceMode(partial)
                ? $"driver '{host.Services.DriverDisplay()("MAINTENANCE_DRIVER", options.Get<AppOptions>().MaintenanceDriver)}'"
                : "application override";
            var warning = $"Application registration failed, but maintenance mode changed through the {source} ({mode.GetType().Name}).";
            await error.WriteLineAsync(warning.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ChangeCacheAsync(IHost host, SettingsStore options, CacheMaintenanceMode cache,
        Func<IMaintenanceMode, CancellationToken, Task> change, bool recovering, CancellationToken cancellationToken)
    {
        // A sample can identify the driver, but must never authorize a shared write.
        if (options.FileName == Path.GetFileName(SettingsStore.SamplePath(root)))
            _ = Definition.LoadConfiguration(root);

        // A failed registration leaves an incomplete host. Use the available services without starting it.
        if (!recovering)
            await host.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSharedCacheMaintenance(cache, options.Get<AppOptions>().MultiServer);
            await change(cache, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!recovering)
                await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static void EnsureSharedCacheMaintenance(CacheMaintenanceMode cache, bool multiServer)
    {
        var required = multiServer ? StoreReach.Everywhere : StoreReach.Machine;
        if (cache.Reach >= required)
            return;
        var scope = multiServer ? "servers" : "processes";
        throw SettingsError.Of("MAINTENANCE_DRIVER=cache", $"requires a cache shared across {scope}. {cache.SingleServerReason} {cache.SingleServerFix}".TrimEnd());
    }
}

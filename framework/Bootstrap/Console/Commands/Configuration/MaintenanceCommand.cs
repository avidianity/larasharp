using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

internal abstract class MaintenanceCommand(string root) : RuntimeCommand
{
    protected async Task ChangeAsync(Func<IMaintenanceMode, CancellationToken, Task> change, CancellationToken cancellationToken)
    {
        var options = Definition.LoadConfiguration(root, allowSample: true);
        using var host = BuildHost(options);
        var scope = host.Services.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var mode = scope.ServiceProvider.GetRequiredService<IMaintenanceMode>();
        if (mode is not CacheMaintenanceMode cache)
        {
            await change(mode, cancellationToken).ConfigureAwait(false);
            return;
        }

        // A sample can identify the driver, but must never authorize a shared write.
        if (options.FileName == Path.GetFileName(SettingsStore.SamplePath(root)))
            _ = Definition.LoadConfiguration(root);

        // Cache providers may need their boot phase before they can accept writes.
        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSharedCacheMaintenance(cache, options.Get<AppOptions>().MultiServer);
            await change(mode, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private IHost BuildHost(SettingsStore options)
    {
        try
        {
            return ConsoleHost.Build(Definition, root, options, Declaration);
        }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        {
            // The built-in file driver still works when an application provider cannot register.
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = root });
            new ConfigurationServiceProvider(options).Register(builder.Services);
            if (!builder.Services.DriverNames<IMaintenanceMode>().Contains(options.Get<AppOptions>().MaintenanceDriver, StringComparer.Ordinal))
                throw;
            return builder.Build();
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

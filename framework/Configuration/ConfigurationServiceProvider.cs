using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Configuration;

public sealed class ConfigurationServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        var repository = new ConfigRepository(options);
        options.Settings.Freeze();
        services.AddSingleton(options);
        services.AddSingleton(options.Settings);
        services.TryAddSingleton(new DriverCatalog(services));
        services.AddSingleton(repository);
        services.AddSingleton<IConfigRepository>(repository);
        services.AddSingleton(options.App);
        if (string.Equals(options.App.MaintenanceDriver, "file", StringComparison.Ordinal))
        {
            services.TryAddSingleton<IMaintenanceMode>(provider =>
                new FileMaintenanceMode(provider.GetService<IHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory));
        }
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        CheckSettings(services, cancellationToken);
        return Task.CompletedTask;
    }

    /// <summary>Checks the final registrations, including in hosts without a provider boot phase.</summary>
    public static void CheckSettings(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        foreach (var check in services.GetServices<SettingsCheck>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            check.Run(services);
        }
    }
}

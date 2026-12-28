using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Configuration;

public sealed class ConfigurationServiceProvider(SettingsStore options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        var catalog = new DriverCatalog(services);
        var repository = new ConfigRepository(options, catalog);
        options.Freeze();
        services.TryAddSingleton(options);
        if (SettingsServices.FindStore(services) != options)
            throw new InvalidOperationException("Register only one SettingsStore instance.");
        services.TryAddSingleton(catalog);
        services.AddSettings<AppOptions>();
        services.AddDriverSetting<IMaintenanceMode>("MAINTENANCE_DRIVER");
        services.AddDriverName<IMaintenanceMode>("file");
        services.AddDriverName<IMaintenanceMode>("cache");
        services.AddSingleton(repository);
        services.AddSingleton<IConfigRepository>(repository);
        if (string.Equals(options.Get<AppOptions>().MaintenanceDriver, "file", StringComparison.Ordinal))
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
        List<string>? errors = null;
        foreach (var check in services.GetServices<SettingsCheck>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                check.Run(services);
            }
            catch (InvalidDataException error) when (SettingsError.IsDriverError(error))
            {
                (errors ??= []).Add(error.Message);
            }
            catch (Exception error) when (errors is not null && error is not (OperationCanceledException or OutOfMemoryException))
            {
                // Without its driver a later check can fail for that reason alone, so the driver errors come first.
            }
        }
        if (errors is not null)
            throw SettingsError.From(new InvalidDataException(string.Join(Environment.NewLine, errors.Distinct(StringComparer.Ordinal))));
    }
}

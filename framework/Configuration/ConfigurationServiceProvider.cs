using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Configuration;

public sealed class ConfigurationServiceProvider(SettingsStore options) : IServiceProviderModule
{
    private static readonly ServiceDescriptor ConfiguredMode = ServiceDescriptor.Singleton<IMaintenanceMode>(static provider =>
        provider.GetRequiredKeyedService<IMaintenanceMode>(provider.RequireStore().Get<AppOptions>().MaintenanceDriver));

    /// <summary>Checks whether the configured driver still supplies the mode without constructing a second driver.</summary>
    public static bool UsesConfiguredMaintenanceMode(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.LastOrDefault(static entry => !entry.IsKeyedService && entry.ServiceType == typeof(IMaintenanceMode)) == ConfiguredMode;
    }

    internal static IReadOnlyList<string> StandaloneModes { get; } = StandaloneNames();

    private static IReadOnlyList<string> StandaloneNames()
    {
        var services = new ServiceCollection();
        AddMaintenanceMode(services);
        return services.DriverNames<IMaintenanceMode>();
    }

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
        services.AddSingleton(repository);
        services.AddSingleton<IConfigRepository>(repository);
        AddMaintenanceMode(services);
    }

    /// <summary>Resolves the configured driver unless the application supplies its own maintenance mode.</summary>
    public static void AddMaintenanceMode(IServiceCollection services)
    {
        services.TryAddKeyedSingleton<IMaintenanceMode>(AppOptions.DefaultMaintenanceDriver, static (provider, _) =>
            new FileMaintenanceMode(provider.GetService<IHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory));
        services.TryAdd(ConfiguredMode);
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

using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Configuration;

/// <summary>Gives service providers access to the settings of their package.</summary>
public static class SettingsServices
{
    /// <summary>Tells whether the host has settings. The host that only reads routes for the contract has none.</summary>
    public static bool HasSettings(this IServiceCollection services) => FindStore(services) is not null;

    /// <summary>Reads settings while providers register.</summary>
    public static T Settings<T>(this IServiceCollection services)
        where T : class, ISettings<T> =>
        (FindStore(services) ?? throw new InvalidOperationException(
            $"The settings section '{T.Section}' is not available, because this host has no settings. Register ConfigurationServiceProvider first."))
        .Get<T>();

    /// <summary>Reads the settings, registers them for injection, and checks them at startup.</summary>
    public static IServiceCollection AddSettings<T>(this IServiceCollection services)
        where T : class, ISettings<T>
    {
        var settings = services.Settings<T>();
        if (services.Any(static service => service.ServiceType == typeof(SettingsCheck)
            && service.ImplementationInstance is SettingsCheck check && check.Settings == typeof(T)))
            return services;
        return services.AddSingleton(settings).AddSingleton(new SettingsCheck(typeof(T), settings.Check));
    }

    /// <summary>Fails when no package registered the driver that a setting selects.</summary>
    public static void CheckDriver<TDriver>(this IServiceProvider services, string setting, string name)
        where TDriver : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(typeof(TDriver), name))
            return;
        var package = DriverPackages.Find(setting, name);
        throw SettingsError.Of($"{setting}={name}", package is null
            ? "names a driver that no installed package registers."
            : $"needs the package {package.Package}.");
    }

    private static SettingsStore? FindStore(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.LastOrDefault(static service => service.ServiceType == typeof(SettingsStore) && !service.IsKeyedService)
            ?.ImplementationInstance as SettingsStore;
    }
}

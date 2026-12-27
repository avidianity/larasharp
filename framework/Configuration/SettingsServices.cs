using Larasharp.Framework.Configuration.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Configuration;

/// <summary>Gives service providers access to the settings of their package.</summary>
public static class SettingsServices
{
    private const string NotRegistered = "names a driver that no installed package registers.";

    /// <summary>Tells whether the host has settings. The host that only reads routes for the contract has none.</summary>
    public static bool HasSettings(this IServiceCollection services) => FindStore(services) is not null;

    /// <summary>Reads settings while providers register.</summary>
    public static T Settings<T>(this IServiceCollection services)
        where T : class, ISettings<T> =>
        (FindStore(services) ?? throw new InvalidOperationException(
            $"The settings section '{T.Section}' is not available, because this host has no settings. Register ConfigurationServiceProvider first."))
        .Get<T>();

    /// <summary>Registers settings for injection and checks the final registration at startup. It does nothing in a host without settings.</summary>
    public static IServiceCollection AddSettings<T>(this IServiceCollection services)
        where T : class, ISettings<T> => services.AddSettings<T>(null);

    /// <summary>Checks the format of supplied values after configuration, including for commands that never start the host.</summary>
    public static IServiceCollection AddSettings<T>(this IServiceCollection services, Action<T>? checkFormat)
        where T : class, ISettings<T>
    {
        if (FindStore(services) is not { } store || !store.Includes(T.Section))
            return services;
        if (services.Any(static service => service.ServiceType == typeof(SettingsCheck)
            && service.ImplementationInstance is SettingsCheck check && check.Settings == typeof(T)))
            return services;
        services.TryAddSingleton(store);
        if (store.SelectSection is not null || checkFormat is not null)
        {
            var settings = store.Get<T>();
            checkFormat?.Invoke(settings);
        }
        return services.AddSingleton(_ => store.Get<T>())
            .AddSingleton(new SettingsCheck(typeof(T), static provider => provider.GetRequiredService<T>().Check(provider)));
    }

    /// <summary>Fails when a setting selects no driver, or one that no package registered. The error shows only a value that can be a driver name.</summary>
    public static void CheckDriver<TDriver>(this IServiceProvider services, string setting, string name, string? subject = null)
        where TDriver : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        if (string.IsNullOrWhiteSpace(name))
            throw SettingsError.Missing(setting);
        if (services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(typeof(TDriver), name))
            return;
        if (!DriverName.IsValid(name))
            throw SettingsError.Of(subject ?? setting, NotRegistered);
        var package = DriverPackages.Find(setting, name);
        var label = subject is null ? $"{setting}={name}" : $"{subject} '{name}'";
        throw SettingsError.Of(label, package is null
            ? NotRegistered
            : $"needs the package {package.Package}.");
    }

    private static SettingsStore? FindStore(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.LastOrDefault(static service => service.ServiceType == typeof(SettingsStore) && !service.IsKeyedService)
            ?.ImplementationInstance as SettingsStore
            ?? (services.LastOrDefault(static service => service.ServiceType == typeof(ApplicationOptions) && !service.IsKeyedService)
                ?.ImplementationInstance as ApplicationOptions)?.Settings;
    }
}

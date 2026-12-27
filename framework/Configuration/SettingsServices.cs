using Larasharp.Framework.Configuration.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Configuration;

/// <summary>Gives service providers access to the settings of their package.</summary>
public static class SettingsServices
{
    /// <summary>Tells whether the host has settings. The host that only reads routes for the contract has none.</summary>
    public static bool HasSettings(this IServiceCollection services) => FindStore(services) is not null;

    /// <summary>Tells whether the host has settings and includes the section of <typeparamref name="T"/>.</summary>
    public static bool IncludesSettings<T>(this IServiceCollection services)
        where T : class, ISettings<T> =>
        FindStore(services)?.Includes(T.Section) == true;

    /// <summary>Finds registered or stored settings of type <typeparamref name="T"/>, or null when absent.</summary>
    public static T? FindSettings<T>(this IServiceProvider services)
        where T : class, ISettings<T>
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService<T>()
            ?? services.GetService<SettingsStore>()?.Get<T>()
            ?? services.GetService<ApplicationOptions>()?.Settings.Get<T>();
    }

    /// <summary>Gets registered or stored settings of type <typeparamref name="T"/>, failing when no store is registered.</summary>
    public static T RequireSettings<T>(this IServiceProvider services)
        where T : class, ISettings<T> =>
        services.FindSettings<T>() ?? throw new InvalidOperationException("No settings store is registered.");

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
        services.TryAddSingleton(new DriverCatalog(services));
        if (store.SelectSection is not null || checkFormat is not null)
        {
            var settings = store.Get<T>();
            checkFormat?.Invoke(settings);
        }
        return services.AddSingleton(_ => store.Get<T>())
            .AddSingleton(new SettingsCheck(typeof(T), static provider => provider.GetRequiredService<T>().Check(provider)));
    }

    /// <summary>Registers driver-specific settings that are read and checked only when <paramref name="isSelected"/> returns true.</summary>
    public static IServiceCollection AddSettingsWhen<T>(this IServiceCollection services, Func<IServiceProvider, bool> isSelected)
        where T : class, ISettings<T>
    {
        ArgumentNullException.ThrowIfNull(isSelected);
        if (FindStore(services) is not { } store || !store.Includes(T.Section))
            return services;
        services.TryAddSingleton(store);
        if (store.SelectSection is not null)
            services.AddSingleton(new SettingsReader(provider => { if (isSelected(provider)) _ = store.Get<T>(); }));
        if (services.Any(static service => service.ServiceType == typeof(SettingsCheck)
            && service.ImplementationInstance is SettingsCheck check && check.Settings == typeof(T)))
            return services;
        return services.AddSingleton(_ => store.Get<T>())
            .AddSingleton(new SettingsCheck(typeof(T), provider => { if (isSelected(provider)) provider.GetRequiredService<T>().Check(provider); }));
    }

    /// <summary>Runs deferred section readers for <c>config:show</c> once all providers have registered.</summary>
    public static void ReadSelectedSettings(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        foreach (var reader in services.GetServices<SettingsReader>())
            reader.Read(services);
    }

    private sealed record SettingsReader(Action<IServiceProvider> Read);

    /// <summary>Marks an environment setting as selecting a keyed <typeparamref name="TDriver"/> so <c>config:show</c> hides unknown values.</summary>
    public static IServiceCollection AddDriverSetting<TDriver>(this IServiceCollection services, string setting)
        where TDriver : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        if (FindStore(services) is null)
            return services;
        services.TryAddSingleton(new DriverCatalog(services));
        if (!services.Any(descriptor => !descriptor.IsKeyedService
            && descriptor.ServiceType == typeof(DriverCatalog.Setting)
            && descriptor.ImplementationInstance is DriverCatalog.Setting registered
            && registered.Name.Equals(setting, StringComparison.OrdinalIgnoreCase)))
        {
            services.AddSingleton(new DriverCatalog.Setting(setting, typeof(TDriver)));
        }
        return services;
    }

    /// <summary>Fails when a setting selects no driver, or one that no package registered. The error shows only a known package driver name.</summary>
    public static void CheckDriver<TDriver>(this IServiceProvider services, string setting, string name, string? subject = null)
        where TDriver : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        if (string.IsNullOrWhiteSpace(name))
            throw SettingsError.Missing(setting);
        if (services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(typeof(TDriver), name))
            return;
        throw SettingsError.UnregisteredDriver(setting, name, subject, services.GetService<DriverCatalog>()?.NamesOf(typeof(TDriver)) ?? []);
    }

    private static SettingsStore? FindStore(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var storeDescriptor = services.LastOrDefault(static service => service.ServiceType == typeof(SettingsStore) && !service.IsKeyedService);
        if (storeDescriptor is not null)
        {
            return storeDescriptor.ImplementationInstance as SettingsStore
                ?? throw new InvalidOperationException(
                    "SettingsStore was registered with a factory or type instead of an instance. Register ConfigurationServiceProvider, services.AddSingleton(options), or services.AddSingleton(store) before other service providers.");
        }

        var optionsDescriptor = services.LastOrDefault(static service => service.ServiceType == typeof(ApplicationOptions) && !service.IsKeyedService);
        if (optionsDescriptor is not null)
        {
            return (optionsDescriptor.ImplementationInstance as ApplicationOptions)?.Settings
                ?? throw new InvalidOperationException(
                    "ApplicationOptions was registered with a factory or type instead of an instance. Register ConfigurationServiceProvider or services.AddSingleton(options) before other service providers.");
        }

        return null;
    }
}

using Larasharp.Framework.Configuration.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Configuration;

/// <summary>Gives service providers access to the settings of their package.</summary>
public static class SettingsServices
{
    /// <summary>Checks whether the maintenance service asks background processing to pause.</summary>
    public static ValueTask<bool> IsInMaintenanceAsync(this IServiceProvider? services, CancellationToken cancellationToken) =>
        services?.GetService<IMaintenanceMode>()?.IsActiveAsync(cancellationToken) ?? ValueTask.FromResult(false);

    /// <summary>Tells whether the host has settings. The host that only reads routes for the contract has none.</summary>
    public static bool HasSettings(this IServiceCollection services) => FindStore(services) is not null;

    /// <summary>Tells whether the host has settings and includes the section of <typeparamref name="T"/>.</summary>
    public static bool IncludesSettings<T>(this IServiceCollection services)
        where T : class, ISettings<T> =>
        FindStore(services)?.Includes(T.Section) == true;

    /// <summary>Resolves the host store and closes it to changes before a service can retain its values.</summary>
    public static SettingsStore? ResolveStore(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService<SettingsStore>() is { } store ? Freeze(services, store) : null;
    }

    /// <summary>Resolves the settings store of a configured host.</summary>
    public static SettingsStore RequireStore(this IServiceProvider services) =>
        services.ResolveStore() ?? throw new InvalidOperationException("No settings store is registered.");

    /// <summary>Keys belong to the configured installation even when a host replaces its runtime environment.</summary>
    public static AppOptions? KeyIdentity(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.ResolveStore()?.Get<AppOptions>() ?? services.GetService<AppOptions>();
    }

    /// <summary>Finds registered or stored settings of type <typeparamref name="T"/>, or null when absent.</summary>
    public static T? FindSettings<T>(this IServiceProvider services)
        where T : class, ISettings<T>
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<T>() is { } registered)
            return registered;
        return services.ResolveStore()?.Get<T>();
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
        services.TryAddSingleton(new DriverCatalog(services));
        if (store.IsDisplay || checkFormat is not null)
        {
            var settings = store.Get<T>();
            checkFormat?.Invoke(settings);
        }
        return services.AddSingleton(provider => Resolve<T>(provider, store))
            .AddSingleton(new SettingsCheck(typeof(T), static provider => provider.GetRequiredService<T>().Check(provider)));
    }

    /// <summary>Registers driver-specific settings that are read and checked only when <paramref name="isSelected"/> returns true.</summary>
    public static IServiceCollection AddSettingsWhen<T>(this IServiceCollection services, Func<IServiceProvider, bool> isSelected)
        where T : class, ISettings<T>
    {
        ArgumentNullException.ThrowIfNull(isSelected);
        if (FindStore(services) is not { } store || !store.Includes(T.Section))
            return services;
        if (store.IsDisplay)
            services.AddSingleton(new SettingsReader(provider => { if (isSelected(provider)) _ = store.Get<T>(); }));
        if (services.Any(static service => service.ServiceType == typeof(SettingsCheck)
            && service.ImplementationInstance is SettingsCheck check && check.Settings == typeof(T)))
            return services;
        return services.AddSingleton(provider => Resolve<T>(provider, store))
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

    /// <summary>Returns a formatter that hides unknown driver names and credentials in diagnostics.</summary>
    public static Func<string, string, string> DriverDisplay(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetRequiredService<DriverCatalog>().MaskDisplay;
    }

    /// <summary>Lists driver registrations before a host or settings store exists.</summary>
    public static IReadOnlyList<string> DriverNames<TDriver>(this IServiceCollection services) where TDriver : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        return new DriverCatalog(services).NamesOf(typeof(TDriver));
    }

    /// <summary>Lists registered driver names without resolving the drivers.</summary>
    public static IReadOnlyList<string> DriverNames<TDriver>(this IServiceProvider services) where TDriver : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService<DriverCatalog>()?.NamesOf(typeof(TDriver)) ?? [];
    }

    /// <summary>Declares the name of a driver registered without a service key, without constructing it for diagnostics.</summary>
    public static void AddDriverName<TDriver>(this IServiceCollection services, string name)
        where TDriver : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        services.TryAddSingleton(new DriverCatalog(services));
        services.AddSingleton(new DriverCatalog.Registration(typeof(TDriver), name));
    }

    /// <summary>Marks an environment setting as selecting a keyed <typeparamref name="TDriver"/> so <c>config:show</c> hides unknown values.</summary>
    public static IServiceCollection AddDriverSetting<TDriver>(this IServiceCollection services, string setting, Func<TDriver, string>? instanceName = null, bool list = false, string? fallback = null)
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
            services.AddSingleton(new DriverCatalog.Setting(setting, typeof(TDriver),
                instanceName is null ? null : instance => instanceName((TDriver)instance), list, fallback));
        }
        return services;
    }

    /// <summary>Declares the settings required by a driver. The owner can check the requirement even before the driver boots.</summary>
    public static void AddDriverDependency<T, TRequired>(this IServiceCollection services, string name, Func<T, string> select,
        Action<IServiceProvider>? require = null, Action<IServiceCollection>? addHealthCheck = null)
        where T : class, ISettings<T>
        where TRequired : class, ISettings<TRequired>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(select);
        services.AddSingleton(new DriverDependency(typeof(T), name, typeof(TRequired),
            provider => provider.FindSettings<T>() is { } settings && select(settings) == name, require));
        if (addHealthCheck is not null && services.HasSettings() && select(services.Settings<T>()) == name)
            addHealthCheck(services);
    }

    /// <summary>Declares that a package without a driver setting requires these settings while <paramref name="isUsed"/> holds.</summary>
    public static void AddSettingsRequirement<TRequired>(this IServiceCollection services, Func<IServiceProvider, bool> isUsed)
        where TRequired : class, ISettings<TRequired>
    {
        ArgumentNullException.ThrowIfNull(isUsed);
        services.AddSingleton(new DriverDependency(typeof(TRequired), TRequired.Section, typeof(TRequired), isUsed, Check: null));
    }

    /// <summary>Tells whether any selected driver or used package requires these settings.</summary>
    public static bool RequiresSettings<T>(this IServiceProvider services)
        where T : class, ISettings<T> =>
        services.GetServices<DriverDependency>().Any(item => item.Required == typeof(T) && item.Selected(services));

    /// <summary>Checks driver dependencies before resolving the driver.</summary>
    public static void CheckDriverDependencies<T>(this IServiceProvider services, string name)
        where T : class, ISettings<T>
    {
        foreach (var item in services.GetServices<DriverDependency>())
        {
            if (item.Owner == typeof(T) && item.Name == name)
                item.Check?.Invoke(services);
        }
    }

    private sealed record DriverDependency(Type Owner, string Name, Type Required,
        Func<IServiceProvider, bool> Selected, Action<IServiceProvider>? Check);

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
        throw SettingsError.UnregisteredDriver(setting, name, subject, services.DriverNames<TDriver>());
    }

    internal static SettingsStore? FindStore(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var stores = services.Where(static entry => !entry.IsKeyedService && entry.ServiceType == typeof(SettingsStore))
            .Select(static entry => entry.ImplementationInstance as SettingsStore
                ?? throw new InvalidOperationException("SettingsStore is registered with a factory or a type, so the providers cannot read the settings. Register the instance with services.AddSingleton(store) before the other service providers."))
            .Distinct().Take(2).ToArray();
        return stores.Length > 1 ? throw Conflict() : stores.FirstOrDefault();
    }

    private static T Resolve<T>(IServiceProvider services, SettingsStore store) where T : class, ISettings<T>
    {
        var settings = Freeze(services, store).Get<T>();
        return settings is ISettingsResolver<T> resolved ? resolved.Resolve(services) : settings;
    }

    private static SettingsStore Freeze(IServiceProvider services, SettingsStore store)
    {
        if (services.GetServices<SettingsStore>().Any(other => other != store))
            throw Conflict();
        store.Freeze();
        return store;
    }

    private static InvalidOperationException Conflict() => new(
        "The application would read different settings. Register only one SettingsStore instance.");
}

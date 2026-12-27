using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Names the database drivers that an application can use. It starts nothing, and it also works when the settings are missing or wrong.</summary>
internal static class InstalledDatabaseDrivers
{
    internal static (string[] Drivers, string? Default) Discover(ApplicationDefinition definition, ApplicationOptions? options)
    {
        var services = new ServiceCollection();
        if (options is not null)
            services.AddSingleton(options);
        BootstrapServiceProvider.RegisterDatabaseDrivers(services);
        var providers = definition.CreateProviders();
        foreach (var provider in providers.Concat(FrameworkProviders.Discover(definition, providers)))
            Register(provider, services);
        var names = services.Where(static service => service.IsKeyedService && service.ServiceType == typeof(IDatabaseDriver))
            .Select(static service => service.ServiceKey).OfType<string>()
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var fallback = services.LastOrDefault(static service => service.ServiceType == typeof(DefaultDatabaseDriver))
            ?.ImplementationInstance is DefaultDatabaseDriver registered ? registered.Name : null;
        return (names, fallback);
    }

    /// <summary>Passes over a provider that needs a missing setting, because a provider without a database driver must not stop the search.</summary>
    private static void Register(IServiceProviderModule provider, IServiceCollection services)
    {
        try
        {
            provider.Register(services);
        }
        catch (Exception error) when (IsSettingsProblem(error))
        {
        }
    }

    internal static bool IsSettingsProblem(Exception error) =>
        error is FileNotFoundException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException;
}

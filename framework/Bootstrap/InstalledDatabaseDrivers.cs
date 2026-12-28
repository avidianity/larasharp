using Larasharp.Framework.Context;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Names the database drivers that an application can use. It starts nothing, and it also works when the settings are missing or wrong.</summary>
internal static class InstalledDatabaseDrivers
{
    internal static string? Configured(ApplicationDefinition definition, string root)
    {
        SettingsStore? options = null;
        try
        {
            options = definition.LoadConfiguration(root);
        }
        catch (Exception error) when (IsSettingsProblem(error))
        {
        }
        return options is null ? SettingsStore.ReadEnvironmentValue(root, "DB_CONNECTION") : options.Get<DatabaseOptions>().Driver;
    }

    internal static async Task<int> PublishAsync(ApplicationDefinition definition, string root, ConsoleContext context, CommandEntry command)
    {
        var services = Registrations(definition);
        services.AddSingleton(new DatabaseOptions(Configured(definition, root)) { BasePath = root });
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        var publish = (ICommand)ActivatorUtilities.CreateInstance(provider, command.Type);
        await publish.HandleAsync(context.Arguments, context.Output.Writer, context.CancellationToken).ConfigureAwait(false);
        return CommandExitCodes.Success;
    }

    private static ServiceCollection Registrations(ApplicationDefinition definition)
    {
        var services = new ServiceCollection();
        new ContextServiceProvider().Register(services);
        var providers = definition.CreateProviders();
        foreach (var provider in providers.Concat(FrameworkProviders.Discover(definition, providers)))
            Register(provider, services);
        return services;
    }

    internal static (string[] Drivers, string? Default) Discover(ApplicationDefinition definition)
    {
        var services = Registrations(definition);
        using var provider = services.BuildServiceProvider();
        var names = provider.DriverNames<IDatabaseDriver>().ToArray();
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

    private static bool IsSettingsProblem(Exception error) =>
        error is FileNotFoundException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException;
}

using Larasharp.Framework.Context;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Commands;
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
        return options is null ? ReadEnvironmentDriver(root) : options.Get<DatabaseOptions>().Driver;
    }

    private static string? ReadEnvironmentDriver(string root)
    {
        var processEnv = SettingsStore.ReadProcessEnvironment();
        if (TryGetNonEmpty(processEnv, "DB_CONNECTION") is { } fromProcess)
            return fromProcess;
        var path = SelectFallbackEnvironmentFile(root, processEnv);
        return path is null ? null : TryGetNonEmpty(SettingsStore.ReadFileRaw(path), "DB_CONNECTION");
    }

    private static string? SelectFallbackEnvironmentFile(string root, Dictionary<string, string> processEnv)
    {
        var target = processEnv.TryGetValue("APP_ENV", out var envTarget) ? envTarget : null;
        var selected = EnvironmentSelection.SelectFile(root, target);
        if (File.Exists(selected))
            return selected;
        if (processEnv.ContainsKey("APP_NAME") || target is not (null or "local"))
            return null;
        var sample = Path.Combine(root, ".env.example");
        return File.Exists(sample) ? sample : null;
    }

    private static string? TryGetNonEmpty(IDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    internal static async Task<int> PublishAsync(ApplicationDefinition definition, string root, ConsoleContext context)
    {
        var services = Registrations(definition);
        services.AddSingleton(new DatabaseOptions(Configured(definition, root)) { BasePath = root });
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        await new MigrationsPublishCommand(provider).HandleAsync(context.Arguments, context.Output.Writer, context.CancellationToken).ConfigureAwait(false);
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

    private static bool IsSettingsProblem(Exception error) =>
        error is FileNotFoundException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException;
}

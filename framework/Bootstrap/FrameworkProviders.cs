using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Bootstrap.Console;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Context;
using Larasharp.Framework.Database;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Events;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Process;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Telemetry;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Registers the providers of the framework, then of the installed packages, then of the application.</summary>
public static class FrameworkProviders
{
    public static void Register(
        IServiceCollection services,
        SettingsStore? options,
        ApplicationDefinition definition,
        IEnumerable<IServiceProviderModule> additional,
        bool validateMultiServer = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(additional);
        var registry = new ProviderRegistry();
        services.AddSingleton(new ApplicationAssembly(definition.ApplicationAssembly));
        if (options is not null)
            services.AddSingleton(options);
        registry.Register(services, new FoundationServiceProvider());
        if (options is not null)
        {
            services.AddSingleton(JobDiscovery.Discover(definition.ApplicationAssembly));
            services.AddScoped<ApplicationServices>();
            services.AddSingleton<Func<IServiceProvider, Func<Task>, Task>>(BindAsync);
            services.AddSingleton<ICommandLine>(provider => new ApplicationCommandLine(definition, provider.GetRequiredService<IHostEnvironment>()));
            registry.Register(services, new ConfigurationServiceProvider(options),
                new ContextServiceProvider(),
                new EncryptionServiceProvider(),
                new DatabaseServiceProvider(), new RedisServiceProvider(),
                new BootstrapServiceProvider(options, definition.RegisterConsoleRoutes, validateMultiServer));
            Http.Bootstrap.HttpServiceProvider.RegisterSettings(services, definition.MapApiRoutes is not null);
            registry.Register(services, CreateFeatures(definition.RegisterBroadcastChannels));
        }
        registry.Register(services, additional);
        var providers = definition.CreateProviders();
        registry.Register(services, providers);
        var discovered = Discover(definition, providers);
        registry.Register(services, discovered.Where(provider => provider is not IModule));
        registry.Register(services, discovered.OfType<IModule>());
        registry.Attach(services);
    }

    /// <summary>Finds the providers and modules in the assembly of the application that it does not register itself.</summary>
    internal static IServiceProviderModule[] Discover(ApplicationDefinition definition, IServiceProviderModule[] registered)
    {
        if (definition.ApplicationAssembly == typeof(FrameworkProviders).Assembly)
            return [];
        var types = registered.Select(provider => provider.GetType()).ToHashSet();
        return [.. Discovery.Create<IServiceProviderModule>(definition.ApplicationAssembly).Where(provider => types.Add(provider.GetType()))];
    }

    /// <summary>The commands of the framework. They are known without settings, because the command list also works without them.</summary>
    internal static IEnumerable<CommandEntry> Commands =>
    [
        .. BootstrapServiceProvider.CommandEntries,
        .. DatabaseServiceProvider.CommandEntries,
        .. CreateFeatures(registerBroadcastChannels: null).OfType<ICommandProvider>().SelectMany(static provider => provider.Commands),
    ];

    private static IServiceProviderModule[] CreateFeatures(Action<IBroadcastChannelRegistry>? registerBroadcastChannels) =>
    [
        new TelemetryServiceProvider(), new LoggingServiceProvider(),
        new CacheServiceProvider(), new FilesystemServiceProvider(),
        new QueueServiceProvider(), new EventServiceProvider(),
        new BroadcastingServiceProvider(registerBroadcastChannels),
        new MailServiceProvider(),
        new NotificationServiceProvider(), new SchedulingServiceProvider(),
        new AuthenticationServiceProvider(), new AuthorizationServiceProvider(), new HashingServiceProvider(),
        new ProcessServiceProvider(),
    ];

    /// <summary>Lets every provider read its settings without building a host, because only the providers know their sections.</summary>
    internal static DriverCatalog ReadSettings(SettingsStore options, ApplicationDefinition definition)
    {
        var services = new ServiceCollection();
        Register(services, options, definition, []);
        using var provider = services.BuildServiceProvider();
        provider.ReadSelectedSettings();
        return new DriverCatalog(services);
    }

    public static Task BindAsync(IServiceProvider provider, Func<Task> action) =>
        ServiceScope.RunAsync(provider.GetRequiredService<ApplicationServices>(), action);
}

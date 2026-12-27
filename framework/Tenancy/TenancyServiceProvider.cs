using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Middleware;
using Larasharp.Framework.Tenancy.Resolvers;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: PackageProvider<Larasharp.Framework.Tenancy.TenancyServiceProvider>]

namespace Larasharp.Framework.Tenancy;

/// <summary>Registers the current tenant, the tenant databases, the request and job handling, and the <c>tenant:*</c> commands.</summary>
/// <param name="configure">Changes the settings in code, after they are read from the environment.</param>
public sealed class TenancyServiceProvider(Action<TenancyOptions>? configure) : IServiceProviderModule, ICommandProvider
{
    /// <summary>Uses the settings from the environment.</summary>
    public TenancyServiceProvider()
        : this(configure: null)
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } =
    [
        typeof(TenantInstallCommand),
        typeof(TenantListCommand),
        typeof(TenantCreateCommand),
        typeof(TenantPauseCommand),
        typeof(TenantResumeCommand),
        typeof(TenantCloseCommand),
        typeof(TenantHostnameCommand),
        typeof(TenantKeyCommand),
        typeof(TenantMigrateCommand),
        typeof(TenantMigrateStatusCommand),
        typeof(TenantMigrateRollbackCommand),
        typeof(TenantSeedCommand),
        typeof(TenantRunCommand),
    ];

    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource(TenancyTelemetry.SourceName);
        services.AddSettings<TenancyOptions>();
        services.Replace(ServiceDescriptor.Singleton<TenancyOptions>(CreateOptions));
        services.TryAddSingleton(TimeProvider.System);
        RegisterTenant(services);
        RegisterDatabases(services);
        RegisterHttp(services);
        RegisterCommands(services);
    }

    private TenancyOptions CreateOptions(IServiceProvider provider)
    {
        var store = provider.GetService<SettingsStore>() ?? provider.GetService<ApplicationOptions>()?.Settings;
        var settings = store?.Get<TenancyOptions>() ?? new TenancyOptions();
        var options = settings with { CentralHosts = [.. settings.CentralHosts], SharedHosts = [.. settings.SharedHosts] };
        configure?.Invoke(options);
        return options.Validated();
    }

    private static void RegisterTenant(IServiceCollection services)
    {
        services.TryAddSingleton<ITenantGate, OpenTenantGate>();
        services.AddSingleton<TenantVisits>();
        services.AddSingleton<TenancyManager>();
        services.AddSingleton<ITenancy>(static provider => provider.GetRequiredService<TenancyManager>());
        services.Replace(ServiceDescriptor.Singleton<IIsolationScope>(static provider => provider.GetRequiredService<TenancyManager>()));
        services.AddSingleton<IJobIsolation, TenantJobs>();
        services.AddSingleton<IScopeStates, TenantStates>();
        services.AddSingleton<IScheduleScopes, TenantSchedules>();
        services.AddScoped<TenantScope>();
        StartScopesWithTenant(services);
    }

    /// <summary>Fixes the tenant of every service scope when its work starts, and adds it to the logs.</summary>
    /// <remarks>The host that only reads the routes, as for <c>contract:generate</c>, has no such work.</remarks>
    private static void StartScopesWithTenant(IServiceCollection services)
    {
        var binding = services.LastOrDefault(static service => service.ServiceType == typeof(Func<IServiceProvider, Func<Task>, Task>));
        if (binding?.ImplementationInstance is not Func<IServiceProvider, Func<Task>, Task> bind)
            return;
        services.AddSingleton<Func<IServiceProvider, Func<Task>, Task>>((provider, action) =>
        {
            _ = provider.GetRequiredService<TenantScope>();
            return provider.GetRequiredService<TenancyManager>().AddToLogsAsync(() => bind(provider, action));
        });
    }

    private static void RegisterDatabases(IServiceCollection services)
    {
        // Without a password, the database package registers no manager, and the container would name a class instead of the setting.
        services.TryAddSingleton<IDatabaseManager>(static _ => throw SettingsError.Missing("DB_PASSWORD"));
        foreach (var files in TenantSql.Files)
            services.AddSingleton(files);
        services.AddSingleton<TenantConnections>();
        services.AddSingleton<TenantDatabasePool>();
        services.AddSingleton<TenantDatabases>();
        services.AddSingleton<TenantCreator>();
        services.AddSingleton<TenantHostnames>();
        services.AddSingleton<TenantKeys>();
        services.AddSingleton<TenantSeeders>();
        services.AddSingleton<TenantStore>();
        services.AddSingleton<ITenantStore>(static provider => provider.GetRequiredService<TenantStore>());
        services.AddScoped<ICentralDatabase, CentralDatabase>();
        services.AddScoped<TenantDatabaseConnection>();
        services.Replace(ServiceDescriptor.Scoped<IDatabaseConnection>(static provider => provider.GetRequiredService<TenantDatabaseConnection>()));
        services.AddSingleton<ICurrentConnection, CurrentTenantConnection>();
    }

    private static void RegisterHttp(IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<IScopedApplication, TenantApplication>();
        services.AddSingleton<ITenantGateway, TenantGateway>();
        services.AddSingleton(static _ => new ScopePipeline(nameof(TenancyApplicationExtensions.UseTenancy), "tenant"));
        services.AddSingleton<IPreflightCheck, TenancyPreflightCheck>();
        services.AddSingleton<TenantLookup>();
        services.AddSingleton<ITenantResolver, HostnameTenantResolver>();
        services.AddSingleton<ITenantResolver, TokenTenantResolver>();
        services.AddSingleton<ITenantResolver, OriginTenantResolver>();
        services.AddSingleton<ITenantResolver, HeaderTenantResolver>();
        services.AddSingleton<ITenantResolver, LinkTenantResolver>();
        services.AddOptions<OutputCacheOptions>().Configure<TenancyOptions, IIsolationScope>(static (cache, options, isolation) =>
        {
            if (options.NormalizedSharedHosts.Count > 0)
                cache.AddBasePolicy(new TenantOutputCachePolicy(options, isolation));
        });
        services.AddSingleton<ITenantResolver, KeyTenantResolver>();
    }

    private static void RegisterCommands(IServiceCollection services)
    {
        services.AddScoped<TenantInstallCommand>();
        services.AddScoped<TenantListCommand>();
        services.AddScoped<TenantCreateCommand>();
        services.AddScoped<TenantPauseCommand>();
        services.AddScoped<TenantResumeCommand>();
        services.AddScoped<TenantCloseCommand>();
        services.AddScoped<TenantHostnameCommand>();
        services.AddScoped<TenantKeyCommand>();
        services.AddScoped<TenantMigrateCommand>();
        services.AddScoped<TenantMigrateStatusCommand>();
        services.AddScoped<TenantMigrateRollbackCommand>();
        services.AddScoped<TenantSeedCommand>();
        services.AddScoped<TenantRunCommand>();
    }
}

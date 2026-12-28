using Larasharp.Framework.Foundation.Drivers;
using Larasharp.Framework.Cache.Commands;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Cache;

public sealed class CacheServiceProvider : IServiceProviderModule, ICommandProvider
{
    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(CacheClearCommand), typeof(CachePruneCommand)];

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ServerCheck>(CheckServers);
        services.AddSettings<CacheOptions>();
        services.AddDriverSetting<ICacheDriver>("CACHE_STORE");
        services.AddTelemetrySource(CacheTelemetry.SourceName);
        services.TryAddKeyedSingleton<ICacheDriver>("array", (provider, _) =>
            new ArrayCache(
                provider.GetService<TimeProvider>() ?? provider.GetService<Clock>(),
                provider.GetService<IMeterFactory>()));
        services.TryAddKeyedSingleton<ICacheDriver, NullCache>("null");
        services.AddAtomicStore(new AtomicStoreCandidate(3, ConfiguredReach, provider =>
            CreateAtomics(provider, DefaultDriver(provider))));
        services.AddMemoryAtomicStore();
        services.AddTransient(provider => new DriverHealthCheck<ICacheDriver>(DefaultDriver(provider)));
        services.AddHealthChecks().AddCheck<DriverHealthCheck<ICacheDriver>>("cache", timeout: TimeSpan.FromSeconds(5));
        services.AddScoped<CacheManager>();
        services.AddScoped(provider => provider.GetRequiredService<CacheManager>().Store());
        services.TryAddSingleton<IMaintenanceMode>(provider =>
        {
            var options = provider.RequireStore();
            if (!string.Equals(options.Get<AppOptions>().MaintenanceDriver, "cache", StringComparison.Ordinal))
                return new FileMaintenanceMode(provider.GetService<IHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory);
            var clock = provider.GetRequiredService<Clock>();
            return new CacheMaintenanceMode(
                DefaultDriver(provider),
                options.Get<AppOptions>().KeyScope,
                clock.Now,
                provider.GetService<TimeProvider>() ?? clock,
                logger: provider.GetService<ILogger<CacheMaintenanceMode>>());
        });
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        services.GetService<CacheOptions>()?.Check(services);
        return Task.CompletedTask;
    }

    private static StoreReach? ConfiguredReach(IServiceProvider provider)
    {
        if (provider.FindSettings<CacheOptions>() is not { } options)
            return null;
        var driver = provider.GetKeyedService<ICacheDriver>(options.Store);
        return driver is ArrayCache or NullCache ? null : driver?.Reach;
    }

    private static CacheAtomicStore CreateAtomics(IServiceProvider provider, ICacheDriver driver)
    {
        var app = provider.KeyIdentity();
        return new CacheAtomicStore(driver, provider.GetService<TimeProvider>() ?? TimeProvider.System, $"{app?.Name}:{app?.Environment}");
    }

    private static ICacheDriver DefaultDriver(IServiceProvider services) =>
        services.GetRequiredKeyedService<ICacheDriver>(services.RequireSettings<CacheOptions>().Store);

    private static void CheckServers(IServiceProvider services, ServerIssues issues)
    {
        var driver = DefaultDriver(services);
        issues.Check("CACHE_STORE", driver, driver.Reach);
        issues.Check("MAINTENANCE_DRIVER", services.GetService<IMaintenanceMode>());
    }
}

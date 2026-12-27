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
            var options = provider.GetRequiredService<ApplicationOptions>();
            if (!string.Equals(options.App.MaintenanceDriver, "cache", StringComparison.Ordinal))
                return new FileMaintenanceMode(provider.GetService<IHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory);
            var clock = provider.GetRequiredService<Clock>();
            return new CacheMaintenanceMode(
                DefaultDriver(provider),
                options.App.KeyScope,
                clock.Now,
                provider.GetService<TimeProvider>() ?? clock,
                logger: provider.GetService<ILogger<CacheMaintenanceMode>>());
        });
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (services.GetService<ApplicationOptions>() is { } options
            && !services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(typeof(ICacheDriver), options.Cache.Store))
            throw new InvalidDataException($"CACHE_STORE={options.Cache.Store} is unavailable. Install its cache package or select a registered store.");
        return Task.CompletedTask;
    }

    private static StoreReach? ConfiguredReach(IServiceProvider provider)
    {
        if (provider.GetService<ApplicationOptions>() is not { } options)
            return null;
        var driver = provider.GetKeyedService<ICacheDriver>(options.Cache.Store);
        return driver is ArrayCache or NullCache ? null : driver?.Reach;
    }

    private static CacheAtomicStore CreateAtomics(IServiceProvider provider, ICacheDriver driver)
    {
        var app = provider.GetService<ApplicationOptions>()?.App;
        return new CacheAtomicStore(driver, provider.GetService<TimeProvider>() ?? TimeProvider.System, $"{app?.Name}:{app?.Environment}");
    }

    private static ICacheDriver DefaultDriver(IServiceProvider services) =>
        services.GetRequiredKeyedService<ICacheDriver>(services.GetRequiredService<ApplicationOptions>().Cache.Store);
}

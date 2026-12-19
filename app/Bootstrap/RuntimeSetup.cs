using Larasharp.Host.Providers;
using Larasharp.Host.Routes.Http;
using Larasharp.Platform.Cache;
using Larasharp.Platform.Config;
using Larasharp.Platform.Configuration;
using Larasharp.Platform.Filesystem;
using Larasharp.Platform.Logging;
using Larasharp.Platform.Support;
using Larasharp.Platform.Telemetry;
using Azure.Storage.Blobs;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Host.Bootstrap;

internal static class RuntimeSetup
{
    internal static void Configure(IHostApplicationBuilder builder, string root, ApplicationOptions options)
    {
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        var services = builder.Services;
        services.AddSingleton(options);
        services.AddScoped<Clock>();
        services.AddHttpContextAccessor();
        services.AddSingleton(_ => new LogFiles(Path.Combine(root, "storage", "logs"), new Clock()));
        services.AddSingleton(_ => new TelemetryProvider(options.Telemetry));
        services.AddScoped(provider => new Log(options.Log, provider.GetRequiredService<Clock>(),
            provider.GetRequiredService<LogFiles>(), new LogContext(
                provider.GetRequiredService<IHttpContextAccessor>().HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N"),
                typeof(RuntimeSetup).Assembly.GetName().Version!.ToString(3), "", null),
            provider.GetRequiredService<TelemetryProvider>().Logger));
        AddDrivers(services, root, options);
        JobServices.AddJobs(services, options);
        services.AddHostedService<Startup>();
    }

    internal static void AddDrivers(IServiceCollection services, string root, ApplicationOptions options)
    {
        if (options.DatabaseConfigured)
            services.AddSingleton(_ => NpgsqlDataSource.Create(ConnectionString(options)));
        if (options.RedisConnection is { } redis)
            services.AddSingleton(_ => ConnectionMultiplexer.Connect(redis.Reveal()));
        services.AddSingleton(provider => new DriverSelection(options.Cache.Store, options.Storage.Disk)
        {
            Database = provider.GetService<NpgsqlDataSource>(),
            Redis = provider.GetService<ConnectionMultiplexer>()?.GetDatabase(),
            LocalDirectory = Path.Combine(root, "storage", "app"),
            Container = options.AzureConnection is { } azure
                ? new BlobContainerClient(azure.Reveal(), options.AzureContainer) : null,
        });
        services.AddSingleton(provider => provider.GetRequiredService<DriverSelection>().Store());
        services.AddSingleton<StorageBackend>(provider => options.Storage.Disk == "array"
            ? new MemoryStorage() : provider.GetRequiredService<DriverSelection>().Disk());
        services.AddScoped(provider => new CacheStore(provider.GetRequiredService<CacheBackend>(),
            options.App.Name + ":" + options.App.Environment, provider.GetRequiredService<Clock>().Now));
        services.AddScoped(provider => new StorageDisk(provider.GetRequiredService<StorageBackend>(),
            options.FileOrigin, Convert.FromHexString(options.FileKey.Reveal()), provider.GetRequiredService<Clock>().Now));
    }

    internal static void Map(WebApplication app)
    {
        _ = app.Services.GetRequiredService<TelemetryProvider>();
        app.Use(async (context, next) =>
        {
            await next(context).ConfigureAwait(false);
            var log = context.RequestServices.GetRequiredService<Log>();
            log.WithContext("status", context.Response.StatusCode);
            await log.WriteAsync(Severity.Info, "http.completed").ConfigureAwait(false);
        });
        ApiRoutes.MapDownloads(app);
    }

    internal static string ConnectionString(ApplicationOptions options)
    {
        if (!options.DatabaseConfigured)
            throw new InvalidDataException("DB_PASSWORD");
        var database = options.Database;
        return new NpgsqlConnectionStringBuilder
        {
            Host = database.Host, Port = database.Port, Database = database.Database,
            Username = database.Username, Password = database.Password.Reveal(),
        }.ConnectionString;
    }

    private sealed class Startup(CacheBackend cache, ApplicationOptions options, NpgsqlDataSource? database = null)
        : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (options.App.Environment == "production")
            {
                var connection = await database!.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
            }
            await InitializeCacheAsync(cache).ConfigureAwait(false);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal static Task InitializeCacheAsync(CacheBackend cache) =>
        cache is PostgresCache postgres ? postgres.InitializeAsync() : Task.CompletedTask;
}

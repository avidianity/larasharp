using Azure.Storage.Blobs;
using Larasharp.Platform.Core;
using Larasharp.Platform.Drivers;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Host;

internal static partial class RuntimeSetup
{
    internal static void Configure(IHostApplicationBuilder builder, string root, ApplicationOptions options)
    {
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        var services = builder.Services;
        services.AddSingleton(options);
        services.AddScoped<Clock>();
        services.AddHttpContextAccessor();
        services.AddSingleton(_ => new LogFiles(Path.Combine(root, "storage", "logs"), new Clock()));
        services.AddSingleton(_ => new Telemetry(options.Telemetry));
        services.AddScoped(provider => new Log(options.Log, provider.GetRequiredService<Clock>(),
            provider.GetRequiredService<LogFiles>(), new LogContext(
                provider.GetRequiredService<IHttpContextAccessor>().HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N"),
                typeof(RuntimeSetup).Assembly.GetName().Version!.ToString(3), "", null),
            provider.GetRequiredService<Telemetry>().Logger));
        AddDrivers(services, root, options);
        AddJobs(services, options);
        services.AddHostedService<Startup>();
    }

    private static void AddDrivers(IServiceCollection services, string root, ApplicationOptions options)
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
        _ = app.Services.GetRequiredService<Telemetry>();
        app.Use(async (context, next) =>
        {
            await next(context).ConfigureAwait(false);
            var log = context.RequestServices.GetRequiredService<Log>();
            log.WithContext("status", context.Response.StatusCode);
            await log.WriteAsync(Severity.Info, "http.completed").ConfigureAwait(false);
        });
        app.MapGet("/files/{**path}", DownloadAsync).ExcludeFromDescription();
    }

    private static async Task DownloadAsync(HttpContext context, StorageDisk disk, ApplicationOptions options)
    {
        var request = context.Request;
        var target = options.FileOrigin.GetLeftPart(UriPartial.Authority) + request.Path + request.QueryString;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var url))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        Stream? stream;
        try
        {
            stream = await disk.OpenUrlAsync(url, context.RequestAborted).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            stream = null;
        }
        if (stream is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await using var lifetime = stream.ConfigureAwait(false);
        context.Response.ContentType = "application/octet-stream";
        context.Response.Headers.ContentDisposition = "attachment";
        context.Response.Headers.CacheControl = "private, no-store";
        await stream.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    private static string ConnectionString(ApplicationOptions options)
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

    private static Task InitializeCacheAsync(CacheBackend cache) =>
        cache is PostgresCache postgres ? postgres.InitializeAsync() : Task.CompletedTask;
}

using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Bootstrap.Console.Commands.Configuration;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Validation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Bootstrap;

public sealed class BootstrapServiceProvider(
    ApplicationOptions options,
    Action<Schedule>? registerSchedule = null,
    bool validateMultiServer = true) : IServiceProviderModule, ICommandProvider
{
    /// <summary>The commands of the application itself, which are also known without settings.</summary>
    public static IReadOnlyList<CommandEntry> CommandEntries { get; } =
    [
        typeof(AboutCommand),
        typeof(ConfigShowCommand),
        typeof(ConfigPublishCommand),
        typeof(LangPublishCommand),
        typeof(EnvInitCommand),
        typeof(KeyGenerateCommand),
        typeof(EnvEncryptCommand),
        typeof(EnvDecryptCommand),
        typeof(DownCommand),
        typeof(UpCommand),
        typeof(MakeMigrationCommand),
    ];

    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands => CommandEntries;

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (validateMultiServer)
            MultiServerValidator.Validate(services, options);
        if (registerSchedule is not null && services.GetService<Schedule>() is { } schedule)
            registerSchedule(schedule);
        return Task.CompletedTask;
    }
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        HttpServiceProvider.RegisterSettings(services);
        new DatabaseCacheServiceProvider().Register(services);
        new RedisCacheServiceProvider().Register(services);
        new AzureFilesystemServiceProvider().Register(services);
        new DatabaseQueueServiceProvider().Register(services);
        new RedisQueueServiceProvider().Register(services);
        new EncryptionBroadcastingServiceProvider().Register(services);
        new PusherBroadcastingServiceProvider().Register(services);
        new RedisBroadcastingServiceProvider().Register(services);
        new BcryptHashingServiceProvider().Register(services);
        new Argon2HashingServiceProvider().Register(services);
        new JwtAuthenticationServiceProvider().Register(services);
        RegisterDatabaseDrivers(services);
        services.TryAddScoped<IDatabaseRuleChecker, DatabaseRuleChecker>();

        services.TryAddSingleton<HttpCacheShutdown>();
        services.AddHostedService(provider => provider.GetRequiredService<HttpCacheShutdown>());
        var prefix = HttpCacheKeys.Prefix(options.App);
        ICacheDriver Driver(IServiceProvider provider) => provider.GetRequiredKeyedService<ICacheDriver>(options.Settings.Get<CacheOptions>().Store);
        services.TryAddSingleton<IThrottleStore>(provider =>
        {
            var driver = Driver(provider);
            var time = provider.GetRequiredService<TimeProvider>();
            return driver is ArrayCache or NullCache
                ? new MemoryThrottleStore(time)
                : provider.GetRequiredService<HttpCacheShutdown>().Track(new CacheThrottleStore(driver, prefix, time));
        });
        services.TryAddSingleton<IIdempotencyClaimStore>(provider =>
        {
            var driver = Driver(provider);
            var http = provider.GetRequiredService<IOptions<HttpOptions>>().Value;
            return driver is ArrayCache or NullCache
                ? new MemoryIdempotencyClaimStore(provider.GetRequiredService<TimeProvider>(), http.IdempotencyLifetime,
                    http.MaxIdempotencyEntries, http.MaxIdempotencyBodyBytes)
                : provider.GetRequiredService<HttpCacheShutdown>().Track(new CacheIdempotencyClaimStore(
                    driver, prefix, http.IdempotencyLifetime, provider.GetService<ILogger<CacheIdempotencyClaimStore>>()));
        });
    }

    /// <summary>Registers the drivers that the framework brings along. They need no settings, so a command can also ask for them alone.</summary>
    internal static void RegisterDatabaseDrivers(IServiceCollection services)
    {
        new PostgresDatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
    }
}

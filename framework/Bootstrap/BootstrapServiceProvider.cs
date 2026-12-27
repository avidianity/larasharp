using Larasharp.Framework.Authentication;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Bootstrap.Console.Commands.Configuration;
using Larasharp.Framework.Bootstrap.Http;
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
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Validation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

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
        new DatabaseCacheServiceProvider().Register(services);
        new RedisCacheServiceProvider().Register(services);
        new AzureFilesystemServiceProvider().Register(services);
        new PostgresQueueServiceProvider().Register(services);
        new RedisQueueServiceProvider().Register(services);
        new EncryptionBroadcastingServiceProvider().Register(services);
        new PusherBroadcastingServiceProvider().Register(services);
        new RedisBroadcastingServiceProvider().Register(services);
        new BcryptHashingServiceProvider().Register(services);
        new Argon2HashingServiceProvider().Register(services);
        new JwtAuthenticationServiceProvider().Register(services);
        RegisterDatabaseDrivers(services);
        if (options.DatabaseConfigured)
            services.TryAddScoped<IDatabaseRuleChecker, DatabaseRuleChecker>();

        if (options.RedisConnection is not null && options.Cache.Store == "redis")
        {
            RegisterHttpStores(
                services,
                provider => HttpRedis.Create(options, provider.GetRequiredService<ConnectionMultiplexer>()),
                static (redis, time) => new RedisThrottleStore(redis, time),
                static (redis, _, lifetime) => new RedisIdempotencyClaimStore(redis, lifetime));
            return;
        }

        if (options.DatabaseConfigured && options.Database.Driver == "pgsql" && options.Cache.Store == "database")
        {
            foreach (var files in HttpPostgres.Files)
                services.AddSingleton(files);
            RegisterHttpStores(
                services,
                provider => HttpPostgres.Create(options, provider.GetRequiredService<PackageSqlFiles>()),
                static (postgres, time) => new PostgresThrottleStore(postgres, time),
                static (postgres, time, lifetime) => new PostgresIdempotencyClaimStore(postgres, time, lifetime));
        }
    }

    /// <summary>Registers the drivers that the framework brings along. They need no settings, so a command can also ask for them alone.</summary>
    internal static void RegisterDatabaseDrivers(IServiceCollection services)
    {
        new PostgresDatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
    }

    private static void RegisterHttpStores<TBackend>(
        IServiceCollection services,
        Func<IServiceProvider, TBackend> createBackend,
        Func<TBackend, TimeProvider, IThrottleStore> createThrottle,
        Func<TBackend, TimeProvider, TimeSpan, IIdempotencyClaimStore> createClaim)
        where TBackend : class
    {
        services.AddSingleton(createBackend);
        services.TryAddSingleton(provider => createThrottle(
            provider.GetRequiredService<TBackend>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(provider => createClaim(
            provider.GetRequiredService<TBackend>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IOptions<HttpOptions>>().Value.IdempotencyLifetime));
    }
}

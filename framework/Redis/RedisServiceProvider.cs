using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Redis.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;
using StackExchange.Redis.KeyspaceIsolation;

namespace Larasharp.Framework.Redis;

public sealed class RedisServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        if (options.RedisConnection is not { } connection)
            return;
        var connectionString = connection.Reveal();
        var prefix = $"application:{options.App.Name}:{options.App.Environment}:";
        services.AddSingleton(_ => ConnectionMultiplexer.Connect(connectionString));
        services.AddSingleton(provider => new RedisManager(
            new RedisConnectionOptions("default", connectionString, KeyPrefix: prefix),
            provider.GetRequiredService<ConnectionMultiplexer>()));
        services.AddSingleton<IRedisManager>(provider => provider.GetRequiredService<RedisManager>());
        services.AddSingleton<IRedisConnection>(provider => provider.GetRequiredService<IRedisManager>().Connection());
        services.AddScoped(provider => provider.GetRequiredService<ConnectionMultiplexer>().GetDatabase().WithKeyPrefix(prefix));
        if (options.Cache.Store == "redis")
            services.AddSingleton(provider => HttpRedis.Create(options, provider.GetRequiredService<ConnectionMultiplexer>()));
        if (options.Cache.Store == "redis" || options.Queue.Connection == "redis")
            services.AddHealthChecks().AddCheck<RedisHealthCheck>("redis", timeout: TimeSpan.FromSeconds(5));
    }

    private sealed class RedisHealthCheck(ConnectionMultiplexer connection) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            await connection.GetDatabase().PingAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
    }
}

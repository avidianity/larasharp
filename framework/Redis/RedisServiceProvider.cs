using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;
using Larasharp.Framework.Http;

namespace Larasharp.Framework.Redis;

public sealed class RedisServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        if (options.RedisConnection is not { } connection)
            return;
        services.AddSingleton(_ => ConnectionMultiplexer.Connect(connection.Reveal()));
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

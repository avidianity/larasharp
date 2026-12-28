using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Redis.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;
using StackExchange.Redis.KeyspaceIsolation;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Redis.RedisServiceProvider>]

namespace Larasharp.Framework.Redis;

public sealed class RedisServiceProvider : IServiceProviderModule, IFailureDescriber
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IFailureDescriber>(this));
        services.AddTelemetrySource(RedisTelemetry.ActivitySourceName);
        if (!services.HasSettings())
            return;
        services.AddSettings<RedisOptions>();
        if (services.Settings<RedisOptions>().Connection is not { IsEmpty: false } connection)
            return;
        var connectionString = connection.Reveal();
        var app = services.Settings<AppOptions>();
        services.AddAtomicStore(new AtomicStoreCandidate(4, _ => StoreReach.Everywhere, provider =>
            new RedisScriptStore(() => provider.GetRequiredService<IConnectionMultiplexer>().GetDatabase(),
                provider.GetRequiredService<TimeProvider>(), $"{app.Name}:{app.Environment}")));
        var prefix = $"application:{app.Name}:{app.Environment}:";
        services.AddSingleton(_ => RedisOptions.Connect(connectionString));
        services.AddSingleton<IConnectionMultiplexer>(provider => provider.GetRequiredService<ConnectionMultiplexer>());
        services.AddSingleton(provider => new RedisManager(
            new RedisConnectionOptions("default", connectionString, KeyPrefix: prefix),
            provider.GetRequiredService<IConnectionMultiplexer>()));
        services.AddSingleton<IRedisManager>(provider => provider.GetRequiredService<RedisManager>());
        services.AddScoped<IRedisConnection>(provider => provider.GetRequiredService<IRedisManager>().Connection());
        services.AddScoped(provider => provider.GetRequiredService<IConnectionMultiplexer>().GetDatabase().WithKeyPrefix(prefix));
    }

    /// <summary>Registers one check even when several drivers use this server.</summary>
    public static void AddHealthCheck(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(static entry => entry.ServiceType == typeof(RedisHealthCheck)))
            return;
        services.AddTransient<RedisHealthCheck>();
        services.AddHealthChecks().AddCheck<RedisHealthCheck>("redis", timeout: TimeSpan.FromSeconds(5));
    }

    internal sealed class RedisHealthCheck(IRedisManager manager) : IHealthCheck
    {
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Health check translates Redis failures into Unhealthy status.")]
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                await manager.Connection().PingAsync(cancellationToken).ConfigureAwait(false);
                return HealthCheckResult.Healthy();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy(Describe(ex), ex);
            }
        }

        /// <summary>Leaves the message of the error out, because it can contain the address of the server.</summary>
        internal static string Describe(Exception error) => error switch
        {
            RedisServerException { Kind: RedisErrorKind.NoAuth or RedisErrorKind.WrongPass or RedisErrorKind.NoPermission or RedisErrorKind.NotPermitted }
                or RedisConnectionException { FailureType: ConnectionFailureType.AuthenticationFailure } => "Redis refused the login or its rights. Check REDIS_CONNECTION.",
            RedisServerException refusal => $"Redis answers with an error ({refusal.Kind}). The log has the details.",
            _ => "Redis does not answer. Check that it runs, and check REDIS_CONNECTION.",
        };
    }

    string? IFailureDescriber.Describe(Exception error) =>
        error is RedisException ? RedisHealthCheck.Describe(error) : null;
}

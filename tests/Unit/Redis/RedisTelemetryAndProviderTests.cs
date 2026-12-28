using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Xunit;

namespace Larasharp.Tests.Unit.Redis;

public sealed class RedisTelemetryAndProviderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EmitsActivitiesAndMetricsForSuccessAndErrors()
    {
        var activities = new ConcurrentQueue<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == RedisTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(activityListener);

        var commands = new ConcurrentQueue<(string Command, string Connection)>();
        var errors = new ConcurrentQueue<(string Command, string ErrorType)>();
        var durations = new ConcurrentQueue<double>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == RedisTelemetry.MeterName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            var tagMap = tags.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value?.ToString(), StringComparer.Ordinal);
            if (instrument.Name == "redis.commands")
                commands.Enqueue((tagMap["redis.command"]!, tagMap["redis.connection"]!));
            else if (instrument.Name == "redis.errors")
                errors.Enqueue((tagMap["redis.command"]!, tagMap["error.type"]!));
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
        {
            if (instrument.Name == "redis.duration")
                durations.Enqueue(value);
        });
        meterListener.Start();

        var host = new InMemoryRedisHost();
        var redis = new RedisConnection("telemetry-test", host.CreateMultiplexer(), database: 3);

        Assert.True(await redis.SetAsync("k", "v").ConfigureAwait(true));
        host.NextCommandError = new IOException("socket reset");
        await Assert.ThrowsAsync<IOException>(() => redis.GetAsync("k")).ConfigureAwait(true);

        Assert.True(await redis.PipelineAsync(batch => batch.StringSetAsync("p", "ok")).ConfigureAwait(true));

        Assert.Throws<InvalidOperationException>(() => redis.Pipeline(_ => throw new InvalidOperationException("pipe boom")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            redis.PipelineAsync<int>(_ => Task.FromException<int>(new InvalidOperationException("async pipe boom")))).ConfigureAwait(true);

        // Verify scope double-dispose is idempotent
        var scope = RedisTelemetry.Start("telemetry-test", 3, "CUSTOM");
        scope.Dispose();
        scope.Dispose();

        Assert.Contains(activities, a => a.DisplayName == "redis SET"
            && Equals(a.GetTagItem("db.system"), "redis")
            && Equals(a.GetTagItem("db.namespace"), 3)
            && Equals(a.GetTagItem("redis.connection"), "telemetry-test"));
        Assert.Contains(activities, a => a.DisplayName == "redis GET"
            && a.Status == ActivityStatusCode.Error
            && Equals(a.GetTagItem("error.type"), typeof(IOException).FullName));
        Assert.Contains(commands, item => item.Command == "SET" && item.Connection == "telemetry-test");
        Assert.Contains(errors, item => item.Command == "GET" && item.ErrorType == nameof(IOException));
        Assert.Contains(errors, item => item.Command == "PIPELINE" && item.ErrorType == nameof(InvalidOperationException));
        Assert.NotEmpty(durations);
    }

    [Fact]
    public async Task ServiceProviderValidatesRegistersAndHealthCheckReportsStatus()
    {
        using var fixture = new Fixture();
        var noRedisOptions = SettingsStore.Load(fixture.PathName);
        var providerWithoutRedis = new RedisServiceProvider();
        Assert.Throws<ArgumentNullException>(() => providerWithoutRedis.Register(null!));

        var emptyServices = new ServiceCollection().AddSingleton(noRedisOptions);
        providerWithoutRedis.Register(emptyServices);
        // An application can open its own connection, so the package offers its telemetry without the setting.
        Assert.Equal(new TelemetrySource("Larasharp.Redis"), Assert.Single(emptyServices, entry => entry.ServiceType == typeof(TelemetrySource)).ImplementationInstance);

        var env = (await File.ReadAllTextAsync(fixture.PathName, Token).ConfigureAwait(true))
            .Replace("# REDIS_CONNECTION=localhost:6379", "REDIS_CONNECTION=localhost:6379", StringComparison.Ordinal)
            .Replace("CACHE_STORE=array", "CACHE_STORE=redis", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, env, Token).ConfigureAwait(true);

        var configuredServices = new ServiceCollection();
        configuredServices.AddSingleton(SettingsStore.Load(fixture.PathName));
        new RedisServiceProvider().Register(configuredServices);
        Assert.Contains(configuredServices, d => d.ServiceType == typeof(ConnectionMultiplexer));
        Assert.Contains(configuredServices, d => d.ServiceType == typeof(IConnectionMultiplexer));
        Assert.Contains(configuredServices, d => d.ServiceType == typeof(IRedisManager));
        Assert.Contains(configuredServices, d => d.ServiceType == typeof(IRedisConnection) && d.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(configuredServices, d => d.ServiceType == typeof(IDatabase));

        // Scoped IRedisConnection resolves fresh connection after PurgeAsync and passes ValidateScopes=true.
        var createdCount = 0;
        var scopedServices = new ServiceCollection();
        scopedServices.AddSingleton<IRedisManager>(_ => new RedisManager(
            new RedisConnectionOptions("default", "localhost:6379"),
            connector: _ =>
            {
                createdCount++;
                return new InMemoryRedisHost().CreateMultiplexer();
            }));
        scopedServices.AddScoped<IRedisConnection>(p => p.GetRequiredService<IRedisManager>().Connection());
        await using (var scopedProvider = scopedServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }))
        {
            IRedisConnection beforePurge;
            using (var scope1 = scopedProvider.CreateScope())
                beforePurge = scope1.ServiceProvider.GetRequiredService<IRedisConnection>();
            await scopedProvider.GetRequiredService<IRedisManager>().PurgeAsync().ConfigureAwait(true);
            using (var scope2 = scopedProvider.CreateScope())
            {
                var afterPurge = scope2.ServiceProvider.GetRequiredService<IRedisConnection>();
                Assert.NotSame(beforePurge, afterPurge);
                Assert.Equal(2, createdCount);
            }
        }

        // A configured server stays available regardless of the selected queue and cache.
        var queueRedisEnv = env
            .Replace("CACHE_STORE=redis", "CACHE_STORE=array", StringComparison.Ordinal)
            .Replace("QUEUE_CONNECTION=sync", "QUEUE_CONNECTION=redis", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, queueRedisEnv, Token).ConfigureAwait(true);
        var queueServices = new ServiceCollection();
        queueServices.AddSingleton(SettingsStore.Load(fixture.PathName));
        new RedisServiceProvider().Register(queueServices);
        Assert.Contains(queueServices, d => d.ServiceType == typeof(IRedisConnection));

        var redisOnlyEnv = queueRedisEnv.Replace("QUEUE_CONNECTION=redis", "QUEUE_CONNECTION=sync", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, redisOnlyEnv, Token).ConfigureAwait(true);
        var redisOnlyServices = new ServiceCollection();
        redisOnlyServices.AddSingleton(SettingsStore.Load(fixture.PathName));
        new RedisServiceProvider().Register(redisOnlyServices);
        Assert.Contains(redisOnlyServices, d => d.ServiceType == typeof(IRedisConnection));

        // Health check healthy, unhealthy, and cancelled paths
        var host = new InMemoryRedisHost();
        var healthManager = new RedisManager(new RedisConnectionOptions("health", "localhost:6379"), host.CreateMultiplexer());
        await using var healthManagerLifetime = healthManager.ConfigureAwait(true);
        var check = new RedisServiceProvider.RedisHealthCheck(healthManager);
        var context = new HealthCheckContext();

        var healthy = await check.CheckHealthAsync(context, Token).ConfigureAwait(true);
        Assert.Equal(HealthStatus.Healthy, healthy.Status);

        host.PingError = new IOException("connection refused");
        var unhealthy = await check.CheckHealthAsync(context, Token).ConfigureAwait(true);
        Assert.Equal(HealthStatus.Unhealthy, unhealthy.Status);
        Assert.IsType<IOException>(unhealthy.Exception);
        Assert.Equal("Redis does not answer. Check that it runs, and check REDIS_CONNECTION.", unhealthy.Description);

        host.PingError = new RedisServerException(RedisErrorKind.NoAuth, CommandFlags.None, "NOAUTH Authentication required.");
        var refused = await check.CheckHealthAsync(context, Token).ConfigureAwait(true);
        Assert.Equal("Redis refused the login or its rights. Check REDIS_CONNECTION.", refused.Description);

        host.PingError = new RedisServerException(RedisErrorKind.Loading, CommandFlags.None, "LOADING Redis is loading the dataset in memory");
        var loading = await check.CheckHealthAsync(context, Token).ConfigureAwait(true);
        Assert.Equal("Redis answers with an error (Loading). The log has the details.", loading.Description);

        host.PingError = null;
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync().ConfigureAwait(true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => check.CheckHealthAsync(context, cancelled.Token)).ConfigureAwait(true);
    }
}

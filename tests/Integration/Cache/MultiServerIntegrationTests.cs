using Larasharp.Framework.Foundation.Contracts;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Http;
using Npgsql;
using StackExchange.Redis;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Integration.Cache;

public sealed class MultiServerIntegrationTests
{
    private static readonly string SharedFileKey = new('b', 64);

    public static bool RedisEnabled => Environment.GetEnvironmentVariable("DRIVER_REDIS") is not null;
    public static bool PostgresEnabled => Environment.GetEnvironmentVariable("DRIVER_POSTGRES") is not null;

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(RedisEnabled))]
    public async Task RedisMultiServerHostsShareRememberMaintenanceAndSurviveClearAndOutage()
    {
        var redis = Environment.GetEnvironmentVariable("DRIVER_REDIS")!;
        var appName = "MultiRedis" + Guid.NewGuid().ToString("N")[..8];
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_NAME"] = appName,
            ["APP_MULTI_SERVER"] = "true",
            ["CACHE_STORE"] = "redis",
            ["MAINTENANCE_DRIVER"] = "cache",
            ["QUEUE_CONNECTION"] = "redis",
            ["FILESYSTEM_DISK"] = "local",
            ["FILESYSTEM_SHARED"] = "true",
            ["FILESYSTEM_KEY"] = SharedFileKey,
            ["BROADCAST_CONNECTION"] = "websocket",
            ["REDIS_CONNECTION"] = redis,
        };

        await VerifyTwoHostsAsync(env, verifyConsoleHosts: true);

        // Verify cache outage preserves active maintenance state with real Redis.
        var mux = await ConnectionMultiplexer.ConnectAsync(redis);
        await using (mux.ConfigureAwait(true))
            await VerifyOutagePreservesStateAsync(new RedisCache(mux.GetDatabase()), appName + ":outage", "Redis outage test");
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(PostgresEnabled))]
    public async Task PostgresMultiServerHostsShareRememberMaintenanceAndSurviveClearAndOutage()
    {
        await CacheSchema.EnsureAsync();
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!);
        var appName = "MultiPg" + Guid.NewGuid().ToString("N")[..8];
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_NAME"] = appName,
            ["APP_MULTI_SERVER"] = "true",
            ["DB_CONNECTION"] = "pgsql",
            ["DB_HOST"] = connection.Host ?? "127.0.0.1",
            ["DB_PORT"] = connection.Port.ToString(CultureInfo.InvariantCulture),
            ["DB_DATABASE"] = connection.Database ?? "postgres",
            ["DB_USERNAME"] = connection.Username ?? "postgres",
            ["DB_PASSWORD"] = connection.Password ?? string.Empty,
            ["CACHE_STORE"] = "database",
            ["MAINTENANCE_DRIVER"] = "cache",
            ["QUEUE_CONNECTION"] = "sync",
            ["FILESYSTEM_DISK"] = "local",
            ["FILESYSTEM_SHARED"] = "true",
            ["FILESYSTEM_KEY"] = SharedFileKey,
            ["BROADCAST_CONNECTION"] = "null",
        };

        await VerifyTwoHostsAsync(env, verifyConsoleHosts: false);

        // Verify cache outage preserves active maintenance state with real PostgreSQL.
        await CacheSchema.EnsureAsync();
        var central = new CentralPostgres(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!);
        await using (central.ConfigureAwait(true))
        {
            var realPg = new DatabaseCache(central.Files);
            await realPg.InitializeAsync(TestContext.Current.CancellationToken);
            await VerifyOutagePreservesStateAsync(realPg, appName + ":outage", "Pg outage test");
        }
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(PostgresEnabled))]
    public async Task CancellingRememberAsyncInsidePostgresTransactionFinishesPromptlyAndKeepsConnectionUsable()
    {
        var token = TestContext.Current.CancellationToken;
        await CacheSchema.EnsureAsync();
        var central = new CentralPostgres(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!);
        await using (central.ConfigureAwait(true))
        {
            var pgCache = new DatabaseCache(central.Files);
            await pgCache.InitializeAsync(TestContext.Current.CancellationToken);
            var store = new CacheStore(pgCache, "PgCancel:" + Guid.NewGuid().ToString("N")[..8], () => DateTimeOffset.UtcNow);

            var connection = await central.Source.OpenConnectionAsync(token);
            await using (connection.ConfigureAwait(true))
            {
                var transaction = await connection.BeginTransactionAsync(token);
                await using (transaction.ConfigureAwait(true))
                {
                    using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var sw = Stopwatch.StartNew();
                    requestCts.CancelAfter(TimeSpan.FromMilliseconds(150));

                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                        store.RememberAsync("pg-sleep-key", TimeSpan.FromMinutes(1), async ct =>
                        {
                            using var cmd = connection.CreateCommand();
                            cmd.Transaction = transaction;
                            cmd.CommandText = "SELECT pg_sleep(10)";
                            await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                            return "completed";
                        }, requestCts.Token));

                    Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Cancellation took too long: {sw.Elapsed}.");
                    await transaction.RollbackAsync(token);
                }

                // Connection must remain cleanly usable immediately after rollback.
                using var probe = connection.CreateCommand();
                probe.CommandText = "SELECT 1";
                Assert.Equal(1, Convert.ToInt32(await probe.ExecuteScalarAsync(token), CultureInfo.InvariantCulture));
            }
        }
    }

    private static async Task VerifyOutagePreservesStateAsync(ICacheDriver realDriver, string scope, string message)
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var toggleable = new OutageCacheDriver(realDriver);
        var writer = new CacheMaintenanceMode(realDriver, scope, clock.Now, clock);
        var reader = new CacheMaintenanceMode(toggleable, scope, clock.Now, clock);

        await writer.ActivateAsync(new MaintenancePayload(Status: 503, RetryAfterSeconds: 20, Message: message), token).ConfigureAwait(true);
        Assert.Equal(message, (await reader.CurrentAsync(token).ConfigureAwait(true))!.Message);

        toggleable.Outage = true;
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(message, (await reader.CurrentAsync(token).ConfigureAwait(true))!.Message);

        toggleable.Outage = false;
        await writer.DeactivateAsync(token).ConfigureAwait(true);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await reader.CurrentAsync(token).ConfigureAwait(true));
    }

    private static async Task VerifyTwoHostsAsync(IReadOnlyDictionary<string, string> env, bool verifyConsoleHosts)
    {
        var token = TestContext.Current.CancellationToken;
        var rootA = RuntimeProcess.CreateWorkspace("hostA ");
        var rootB = RuntimeProcess.CreateWorkspace("hostB ");
        try
        {
            TestEnvFile.Write(rootA.FullName, env);
            TestEnvFile.Write(rootB.FullName, env);

            var clockA = new Clock();
            var clockB = new Clock();

            var setupA = new ApplicationBuilderOptions
            {
                Services = services =>
                {
                    TestRoutes.Controllers(typeof(HealthController))(services);
                    services.AddSingleton(clockA);
                    services.AddSingleton<TimeProvider>(clockA);
                },
            };
            var setupB = new ApplicationBuilderOptions
            {
                Services = services =>
                {
                    TestRoutes.Controllers(typeof(HealthController))(services);
                    services.AddSingleton(clockB);
                    services.AddSingleton<TimeProvider>(clockB);
                },
            };

            var hostA = Application.Configure().CreateWeb(["--urls", "http://127.0.0.1:0"], setupA, rootA.FullName);
            await using (hostA.ConfigureAwait(true))
            {
                var hostB = Application.Configure().CreateWeb(["--urls", "http://127.0.0.1:0"], setupB, rootB.FullName);
                await using (hostB.ConfigureAwait(true))
                {
                    await hostA.StartAsync(token).ConfigureAwait(true);
                    await hostB.StartAsync(token).ConfigureAwait(true);

                    using var clientA = new HttpClient { BaseAddress = new Uri(hostA.Urls.Single()) };
                    using var clientB = new HttpClient { BaseAddress = new Uri(hostB.Urls.Single()) };

                    // 1. Single-flight RememberAsync across both hosts: one computation total.
                    var key = "singleflight:" + Guid.NewGuid().ToString("N");
                    var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var executions = 0;

                    Task<string> Compute()
                    {
                        Interlocked.Increment(ref executions);
                        started.TrySetResult();
                        return gate.Task;
                    }

                    using var scopeA = hostA.Services.CreateScope();
                    using var scopeB = hostB.Services.CreateScope();
                    var cacheA = scopeA.ServiceProvider.GetRequiredService<CacheStore>();
                    var cacheB = scopeB.ServiceProvider.GetRequiredService<CacheStore>();

                    var callA = cacheA.RememberAsync(key, TimeSpan.FromMinutes(1), Compute, token);
                    await started.Task.WaitAsync(token).ConfigureAwait(true);
                    var callB = cacheB.RememberAsync(key, TimeSpan.FromMinutes(1), Compute, token);

                    gate.SetResult("shared-across-hosts");
                    var values = await Task.WhenAll(callA, callB).ConfigureAwait(true);
                    Assert.Equal(1, Volatile.Read(ref executions));
                    Assert.Equal(["shared-across-hosts", "shared-across-hosts"], values);

                    var now = DateTimeOffset.UtcNow;
                    clockA.Freeze(now);
                    clockB.Freeze(now);

                    // 2. Maintenance down on Host A is seen by Host B; cache:clear preserves it.
                    var maintenanceA = hostA.Services.GetRequiredService<IMaintenanceMode>();
                    await maintenanceA.ActivateAsync(new MaintenancePayload(
                        Status: StatusCodes.Status503ServiceUnavailable,
                        RetryAfterSeconds: 60,
                        Secret: "cluster-bypass",
                        Message: "Cluster upgrade."), token).ConfigureAwait(true);

                    clockB.Advance(TimeSpan.FromSeconds(1));
                    using var downOnB = await clientB.GetAsync(new Uri("/health", UriKind.Relative), token).ConfigureAwait(true);
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, downOnB.StatusCode);

                    // cache:clear / ClearAsync must NOT delete maintenance mode.
                    await cacheA.PutAsync("ephemeral", "gone", TimeSpan.FromMinutes(1)).ConfigureAwait(true);
                    await cacheA.ClearAsync().ConfigureAwait(true);
                    Assert.Null(await cacheB.GetAsync("ephemeral").ConfigureAwait(true));

                    clockB.Advance(TimeSpan.FromSeconds(1));
                    using var stillDownOnB = await clientB.GetAsync(new Uri("/health", UriKind.Relative), token).ConfigureAwait(true);
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, stillDownOnB.StatusCode);

                    // 3. Maintenance up on Host A restores Host B.
                    await maintenanceA.DeactivateAsync(token).ConfigureAwait(true);
                    clockB.Advance(TimeSpan.FromSeconds(1));
                    using var liveOnB = await clientB.GetAsync(new Uri("/health", UriKind.Relative), token).ConfigureAwait(true);
                    Assert.Equal(HttpStatusCode.OK, liveOnB.StatusCode);

                    if (verifyConsoleHosts)
                    {
                        var line = CommandRegistry.Create(rootA.FullName);
                        RuntimeCommands.Register(line, Application.Configure(), rootA.FullName);
                        Assert.Equal(0, await line.RunAsync(["queue:work", "--stop-when-empty", "--once"], TextWriter.Null, TextWriter.Null, null, token).ConfigureAwait(true));
                        Assert.Equal(0, await line.RunAsync(["schedule:run"], TextWriter.Null, TextWriter.Null, null, token).ConfigureAwait(true));
                    }

                    await hostB.StopAsync(token).ConfigureAwait(true);
                    await hostA.StopAsync(token).ConfigureAwait(true);
                }
            }
        }
        finally
        {
            rootA.Delete(true);
            rootB.Delete(true);
        }
    }

    private sealed class OutageCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public bool Outage { get; set; }

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            Outage
                ? Task.FromException<CacheEntry?>(new IOException("Simulated cache outage."))
                : inner.ExecuteAsync(operation, cancellationToken);
    }
}

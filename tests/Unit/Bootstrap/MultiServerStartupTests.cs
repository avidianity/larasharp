using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Queue;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

public sealed class MultiServerStartupTests : IDisposable
{
    private static readonly string SharedFileKey = new('a', 64);
    private const string RedactedMarker = "marker-98765";

    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("multiserver ");
    private string Root => workspace.FullName;

    public void Dispose() => workspace.Delete(true);

    [Fact]
    public async Task DefaultMultiServerFalseAllowsSingleServerDrivers()
    {
        WriteEnv(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_MULTI_SERVER"] = "false",
            ["CACHE_STORE"] = "array",
            ["FILESYSTEM_DISK"] = "local",
            ["FILESYSTEM_KEY"] = "change-me",
        });

        await using var app = CreateWeb();
        await app.StartAsync(TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CleanMultiServerSetupStartsForWebQueueAndScheduler()
    {
        WriteEnv(MultiServerBaseEnv());

        await using var app = CreateWeb(ConfigureSharedServices);
        await app.StartAsync(TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken);

        var (queueExit, _) = await RunConsoleAsync(
            ["queue:work", "--stop-when-empty", "--once"],
            ConfigureSharedServices);
        Assert.Equal(0, queueExit);

        var (scheduleExit, _) = await RunConsoleAsync(
            ["schedule:run"],
            ConfigureSharedServices);
        Assert.Equal(0, scheduleExit);
    }

    [Theory]
    [InlineData("array", "ArrayCache")]
    [InlineData("null", "NullCache")]
    public async Task RefusesSingleServerCacheStoreAlone(string store, string expectedDriver)
    {
        var env = MultiServerBaseEnv();
        env["CACHE_STORE"] = store;
        WriteEnv(env);

        var error = await AssertWebStartupRefusedAsync(ConfigureSharedServices);
        Assert.Contains("CACHE_STORE", error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedDriver, error.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", error.Message, StringComparison.Ordinal);
        Assert.Single(IssueLines(error.Message));
    }

    [Fact]
    public async Task RefusesFilesystemArrayAndLocalUnlessShared()
    {
        var env = MultiServerBaseEnv();
        env["FILESYSTEM_DISK"] = "array";
        WriteEnv(env);

        var arrayError = await AssertWebStartupRefusedAsync(ConfigureSharedServices);
        Assert.Contains("FILESYSTEM_DISK", arrayError.Message, StringComparison.Ordinal);
        Assert.Contains("MemoryStorage", arrayError.Message, StringComparison.Ordinal);
        Assert.Single(IssueLines(arrayError.Message));

        env["FILESYSTEM_DISK"] = "local";
        env["FILESYSTEM_SHARED"] = "false";
        WriteEnv(env);

        var localError = await AssertWebStartupRefusedAsync(ConfigureSharedServices);
        Assert.Contains("FILESYSTEM_DISK", localError.Message, StringComparison.Ordinal);
        Assert.Contains("LocalStorage", localError.Message, StringComparison.Ordinal);
        Assert.Contains("FILESYSTEM_SHARED=true", localError.Message, StringComparison.Ordinal);
        Assert.Single(IssueLines(localError.Message));

        env["FILESYSTEM_SHARED"] = "true";
        WriteEnv(env);

        await using var app = CreateWeb(ConfigureSharedServices);
        await app.StartAsync(TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RefusesGeneratedFilesystemKeyAlone()
    {
        var env = MultiServerBaseEnv();
        env["FILESYSTEM_KEY"] = "change-me";
        WriteEnv(env);

        var error = await AssertWebStartupRefusedAsync(ConfigureSharedServices);
        Assert.Contains("FILESYSTEM_KEY", error.Message, StringComparison.Ordinal);
        Assert.Single(IssueLines(error.Message));
    }

    [Theory]
    [InlineData("throttle", "RATE_LIMIT_PER_MINUTE", "MemoryThrottleStore")]
    [InlineData("idempotency", "HTTP_IDEMPOTENCY", "MemoryIdempotencyClaimStore")]
    [InlineData("maintenance", "MAINTENANCE_DRIVER", "FileMaintenanceMode")]
    [InlineData("atomics", "IAtomicStore", "CacheAtomicStore")]
    public async Task RefusesInMemoryOrFileStoreAlone(string omit, string expectedSetting, string expectedType)
    {
        WriteEnv(MultiServerBaseEnv());

        var error = await AssertWebStartupRefusedAsync(services => ConfigureSharedServices(
            services,
            includeThrottle: omit != "throttle",
            includeIdempotency: omit != "idempotency",
            includeMaintenance: omit != "maintenance",
            includeAtomics: omit != "atomics"));
        Assert.Contains(expectedSetting, error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedType, error.Message, StringComparison.Ordinal);
        Assert.Single(IssueLines(error.Message));
    }

    [Fact]
    public async Task RefusesALockStoreAndAQueueThatReachOnlyOneMachine()
    {
        var env = MultiServerBaseEnv();
        env["QUEUE_CONNECTION"] = "file";
        WriteEnv(env);

        var error = await AssertWebStartupRefusedAsync(services =>
        {
            ConfigureSharedServices(services, includeAtomics: false);
            services.AddSingleton(new QueueConnection("file", new FakeQueueDriver { Reach = StoreReach.Machine }));
            services.AddSingleton<IAtomicStore>(
                new DelegatingAtomicStore(new MemoryAtomicStore(TimeProvider.System)) { Reach = StoreReach.Machine });
        });

        Assert.Contains("CACHE_STORE", error.Message, StringComparison.Ordinal);
        Assert.Collection(
            IssueLines(error.Message),
            line => Assert.StartsWith("- QUEUE_CONNECTION: The queue connection 'file' keeps its jobs on one machine.", line, StringComparison.Ordinal),
            line => Assert.StartsWith(
                "- IAtomicStore: DelegatingAtomicStore keeps job locks, scheduler locks, rate limits, and restart signals on one machine.",
                line,
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefusesWebSocketWithoutBackplaneAndAllowsWithBackplane()
    {
        var env = MultiServerBaseEnv();
        env["BROADCAST_CONNECTION"] = "websocket";
        WriteEnv(env);

        var error = await AssertWebStartupRefusedAsync(ConfigureSharedServices);
        Assert.Contains("BROADCAST_CONNECTION", error.Message, StringComparison.Ordinal);
        Assert.Contains("WebSocketBroadcastDriver", error.Message, StringComparison.Ordinal);
        Assert.Single(IssueLines(error.Message));

        await using var app = CreateWeb(services =>
        {
            ConfigureSharedServices(services);
            services.AddSingleton<IBroadcastBackplane>(new SharedBackplane());
        });
        await app.StartAsync(TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("shared", "- DB_CONNECTION: SqliteDatabaseDriver")]
    [InlineData("database", "- CACHE_STORE: DatabaseCache|- DB_CONNECTION: SqliteDatabaseDriver")]
    public async Task RefusesSqliteDatabaseAndTheCacheInIt(string store, string expected)
    {
        var env = MultiServerBaseEnv();
        env["CACHE_STORE"] = store;
        env["DB_CONNECTION"] = "sqlite";
        env["DB_DATABASE"] = Path.Combine(Root, "test.sqlite");
        WriteEnv(env);

        var error = await AssertWebStartupRefusedAsync(ConfigureSharedServices);
        var issues = IssueLines(error.Message).Select(static line => string.Join(' ', line.Split(' ').Take(3))).Order(StringComparer.Ordinal);
        Assert.Equal(expected, string.Join('|', issues));
    }

    [Fact]
    public async Task RefusesArrayBroadcastMailNotificationsAndInMemoryUsers()
    {
        var env = MultiServerBaseEnv();
        env["BROADCAST_CONNECTION"] = "array";
        env["MAIL_MAILER"] = "failover";
        env["MAIL_FAILOVER_MAILERS"] = "log,array";
        env["NOTIFICATION_TRANSPORT"] = "array";
        WriteEnv(env);

        var error = await AssertWebStartupRefusedAsync(services =>
        {
            ConfigureSharedServices(services);
            services.AddSingleton<INotificationStore, MemoryNotificationStore>();
            services.AddSingleton<IAuthUserProvider, InMemoryUserProvider>();
        });
        Assert.Contains("BROADCAST_CONNECTION", error.Message, StringComparison.Ordinal);
        Assert.Contains("MAIL_FAILOVER_MAILERS", error.Message, StringComparison.Ordinal);
        Assert.Contains("NOTIFICATION_TRANSPORT", error.Message, StringComparison.Ordinal);
        Assert.Contains("INotificationStore", error.Message, StringComparison.Ordinal);
        Assert.Contains("IAuthUserProvider", error.Message, StringComparison.Ordinal);
        Assert.Equal(5, IssueLines(error.Message).Length);

        env["BROADCAST_CONNECTION"] = "null";
        env["NOTIFICATION_TRANSPORT"] = "log";
        env["MAIL_MAILER"] = "roundrobin";
        env["MAIL_ROUNDROBIN_MAILERS"] = "log,array";
        WriteEnv(env);

        var roundRobinError = await AssertWebStartupRefusedAsync(ConfigureSharedServices);
        Assert.Contains("MAIL_ROUNDROBIN_MAILERS", roundRobinError.Message, StringComparison.Ordinal);
        Assert.Single(IssueLines(roundRobinError.Message));
    }

    [Fact]
    public async Task ReportsAllProblemsInOneMessageWithoutLeakingSecrets()
    {
        WriteEnv(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_MULTI_SERVER"] = "true",
            ["CACHE_STORE"] = "array",
            ["FILESYSTEM_DISK"] = "local",
            ["FILESYSTEM_KEY"] = "change-me",
            ["DB_CONNECTION"] = "sqlite",
            ["DB_DATABASE"] = Path.Combine(Root, "db-" + RedactedMarker + ".sqlite"),
            ["BROADCAST_CONNECTION"] = "websocket",
            ["BROADCAST_WEBSOCKET_SECRET"] = RedactedMarker,
            ["MAIL_MAILER"] = "array",
            ["NOTIFICATION_TRANSPORT"] = "array",
        });

        var error = await AssertWebStartupRefusedAsync();
        Assert.Contains("CACHE_STORE", error.Message, StringComparison.Ordinal);
        Assert.Contains("FILESYSTEM_DISK", error.Message, StringComparison.Ordinal);
        Assert.Contains("FILESYSTEM_KEY", error.Message, StringComparison.Ordinal);
        Assert.Contains("DB_CONNECTION", error.Message, StringComparison.Ordinal);
        Assert.Contains("MAINTENANCE_DRIVER", error.Message, StringComparison.Ordinal);
        Assert.Contains("RATE_LIMIT_PER_MINUTE", error.Message, StringComparison.Ordinal);
        Assert.Contains("HTTP_IDEMPOTENCY", error.Message, StringComparison.Ordinal);
        Assert.Contains("IAtomicStore", error.Message, StringComparison.Ordinal);
        Assert.Contains("BROADCAST_CONNECTION", error.Message, StringComparison.Ordinal);
        Assert.Contains("MAIL_MAILER", error.Message, StringComparison.Ordinal);
        Assert.Contains("NOTIFICATION_TRANSPORT", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(RedactedMarker, error.Message, StringComparison.Ordinal);
        Assert.True(IssueLines(error.Message).Length >= 10);
    }

    [Fact]
    public async Task RefusesCustomMarkedDriverForWebQueueAndScheduler()
    {
        var env = MultiServerBaseEnv();
        env["CACHE_STORE"] = "custom-local";
        WriteEnv(env);

        void ConfigureWithCustomCache(IServiceCollection services)
        {
            ConfigureSharedServices(services);
            services.AddKeyedSingleton<ICacheDriver>("custom-local", new CustomSingleServerCache());
        }

        var webError = await AssertWebStartupRefusedAsync(ConfigureWithCustomCache);
        Assert.Contains("CACHE_STORE", webError.Message, StringComparison.Ordinal);
        Assert.Contains("CustomSingleServerCache keeps state on one node.", webError.Message, StringComparison.Ordinal);
        Assert.Contains("Switch to a shared cache.", webError.Message, StringComparison.Ordinal);

        var (queueExit, queueErr) = await RunConsoleAsync(["queue:work", "--stop-when-empty", "--once"], ConfigureWithCustomCache);
        Assert.Equal(1, queueExit);
        Assert.Contains("CustomSingleServerCache keeps state on one node.", queueErr, StringComparison.Ordinal);

        var (scheduleExit, scheduleErr) = await RunConsoleAsync(["schedule:run"], ConfigureWithCustomCache);
        Assert.Equal(1, scheduleExit);
        Assert.Contains("CustomSingleServerCache keeps state on one node.", scheduleErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusesGeneratedAppKeyAlone()
    {
        var env = MultiServerBaseEnv();
        env["APP_ENV"] = "local";
        env["APP_KEY"] = "";
        WriteEnv(env);

        var error = await AssertWebStartupRefusedAsync(ConfigureSharedServices);
        Assert.Contains("APP_KEY", error.Message, StringComparison.Ordinal);
        Assert.Single(IssueLines(error.Message));
    }

    [Fact]
    public async Task OperatorRepairCommandsRunEvenWhenUnrelatedMultiServerSettingIsRefused()
    {
        var env = MultiServerBaseEnv();
        env["MAINTENANCE_DRIVER"] = "cache";
        env["FILESYSTEM_DISK"] = "local";
        env["FILESYSTEM_SHARED"] = "false";
        WriteEnv(env);

        var (aboutExit, _) = await RunConsoleAsync(["about"], ConfigureSharedServices);
        Assert.Equal(0, aboutExit);

        var (downExit, _) = await RunConsoleAsync(["down"], ConfigureSharedServices);
        Assert.Equal(0, downExit);

        var (upExit, _) = await RunConsoleAsync(["up"], ConfigureSharedServices);
        Assert.Equal(0, upExit);

        var (clearExit, _) = await RunConsoleAsync(["cache:clear"], ConfigureSharedServices);
        Assert.Equal(0, clearExit);

        var (restartExit, _) = await RunConsoleAsync(["queue:restart"], ConfigureSharedServices);
        Assert.Equal(0, restartExit);

        // Runtime commands still enforce multi-server validation.
        var (workExit, workErr) = await RunConsoleAsync(["queue:work", "--stop-when-empty", "--once"], ConfigureSharedServices);
        Assert.Equal(1, workExit);
        Assert.Contains("FILESYSTEM_DISK", workErr, StringComparison.Ordinal);

        var (scheduleExit, scheduleErr) = await RunConsoleAsync(["schedule:run"], ConfigureSharedServices);
        Assert.Equal(1, scheduleExit);
        Assert.Contains("FILESYSTEM_DISK", scheduleErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownAndUpRefuseSingleServerCacheMaintenanceDriver()
    {
        WriteEnv(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_MULTI_SERVER"] = "false",
            ["MAINTENANCE_DRIVER"] = "cache",
            ["CACHE_STORE"] = "array",
        });

        var (downExit, downErr) = await RunConsoleAsync(["down"], static _ => { });
        Assert.Equal(1, downExit);
        Assert.Contains("ArrayCache", downErr, StringComparison.Ordinal);

        var (upExit, upErr) = await RunConsoleAsync(["up"], static _ => { });
        Assert.Equal(1, upExit);
        Assert.Contains("ArrayCache", upErr, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> MultiServerBaseEnv() => new(StringComparer.Ordinal)
    {
        ["APP_MULTI_SERVER"] = "true",
        ["CACHE_STORE"] = "shared",
        ["FILESYSTEM_DISK"] = "shared",
        ["FILESYSTEM_KEY"] = SharedFileKey,
        ["QUEUE_CONNECTION"] = "sync",
        ["BROADCAST_CONNECTION"] = "null",
        ["MAIL_MAILER"] = "log",
        ["NOTIFICATION_TRANSPORT"] = "log",
    };

    private void WriteEnv(IReadOnlyDictionary<string, string> overrides) =>
        TestEnvFile.Write(Root, overrides);

    private WebApplication CreateWeb(Action<IServiceCollection>? configureServices = null) =>
        Application.Configure().CreateWeb(
            ["--urls", "http://127.0.0.1:0"],
            new ApplicationBuilderOptions { Services = configureServices },
            Root);

    private async Task<InvalidDataException> AssertWebStartupRefusedAsync(Action<IServiceCollection>? configureServices = null)
    {
        var app = CreateWeb(configureServices);
        await using (app.ConfigureAwait(true))
            return await Assert.ThrowsAsync<InvalidDataException>(() => app.StartAsync(TestContext.Current.CancellationToken)).ConfigureAwait(true);
    }

    private async Task<(int Exit, string Error)> RunConsoleAsync(string[] args, Action<IServiceCollection> configureServices)
    {
        var definition = ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithProviders(() => [new ExtraServicesProvider(configureServices)]);
        var line = CommandRegistry.Create(Root);
        RuntimeCommands.Register(line, definition, Root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await line.RunAsync(args, output, error, null, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return (exit, error.ToString());
    }

    private static string[] IssueLines(string message) =>
        message.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("- ", StringComparison.Ordinal))
            .ToArray();

    private static void ConfigureSharedServices(IServiceCollection services) =>
        ConfigureSharedServices(services, includeThrottle: true, includeIdempotency: true, includeMaintenance: true, includeAtomics: true);

    private static void ConfigureSharedServices(
        IServiceCollection services,
        bool includeThrottle = true,
        bool includeIdempotency = true,
        bool includeMaintenance = true,
        bool includeAtomics = true)
    {
        services.AddKeyedSingleton<ICacheDriver>("shared", new SharedCacheDriver());
        services.AddKeyedSingleton<IFilesystemDriver>("shared", new SharedFilesystemDriver());
        if (includeThrottle)
            services.AddSingleton<IThrottleStore>(new SharedThrottleStore());
        else
            services.AddSingleton<IThrottleStore>(new MemoryThrottleStore(TimeProvider.System));
        if (includeIdempotency)
            services.AddSingleton<IIdempotencyClaimStore>(new SharedIdempotencyStore());
        else
            services.AddSingleton<IIdempotencyClaimStore>(new MemoryIdempotencyClaimStore(TimeProvider.System, TimeSpan.FromHours(1)));
        if (includeMaintenance)
            services.AddSingleton<IMaintenanceMode>(new SharedMaintenanceMode());
        if (includeAtomics)
            services.AddSingleton<IAtomicStore>(new SharedAtomicStore());
        else
            services.AddSingleton<IAtomicStore>(provider => new CacheAtomicStore(
                provider.GetRequiredKeyedService<ICacheDriver>("array"), TimeProvider.System, "test"));
    }

    private sealed class ExtraServicesProvider(Action<IServiceCollection> configure) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => configure(services);
    }

    private sealed class CustomSingleServerCache : ICacheDriver, ISingleServerOnly
    {
        public StoreReach Reach => StoreReach.Process;
        public string SingleServerReason => "CustomSingleServerCache keeps state on one node.";
        public string SingleServerFix => "Switch to a shared cache.";
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) => Task.FromResult<CacheEntry?>(null);
    }

    private sealed class SharedCacheDriver : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Everywhere;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) => Task.FromResult<CacheEntry?>(null);
    }

    private sealed class SharedFilesystemDriver : IFilesystemDriver
    {
        public Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);
        public Task<(Stream Content, Visibility Visibility)?> GetWithVisibilityAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult<(Stream Content, Visibility Visibility)?>(null);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class SharedThrottleStore : IThrottleStore
    {
        public ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(string limiter, string caller, TimeSpan window, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult((1L, DateTimeOffset.UtcNow + window));
        public ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class SharedIdempotencyStore : IIdempotencyClaimStore
    {
        public Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
        public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response) => Task.CompletedTask;
        public Task AbandonAsync(IdempotencyOwner owner) => Task.CompletedTask;
        public Task ReleaseAsync(IdempotencyOwner owner) => Task.CompletedTask;
    }

    private sealed class SharedMaintenanceMode : IMaintenanceMode
    {
        public ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask<MaintenancePayload?> CurrentAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<MaintenancePayload?>(null);
        public Task ActivateAsync(MaintenancePayload payload, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class SharedAtomicStore : IAtomicStore
    {
        public StoreReach Reach => StoreReach.Everywhere;
        public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task ForgetAsync(string key, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) => Task.FromResult<long?>(null);
        public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<int> PruneAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    private sealed class SharedBackplane : IBroadcastBackplane
    {
        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> onMessage, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(new NoopDisposable());
        private sealed class NoopDisposable : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}

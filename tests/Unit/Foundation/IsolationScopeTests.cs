using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation;

public sealed class IsolationScopeTests
{
    [Fact]
    public void IsolationKeyPreservesUnscopedKeysAndPreventsCollisions()
    {
        Assert.Null(NullIsolationScope.Instance.Current);
        Assert.Equal("unique:job:1", IsolationKey.Scope("unique:job:1", null));
        Assert.Null(IsolationKey.PathPrefix(null));

        var baseKey = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        Assert.Equal(baseKey, IsolationKey.DeriveKey(baseKey, null));

        var scopeA = IsolationKey.Scope("same-key", "tenant-a");
        var scopeB = IsolationKey.Scope("same-key", "tenant-b");
        Assert.NotEqual(scopeA, scopeB);
        Assert.NotEqual("same-key", scopeA);

        var spoofedKey = IsolationKey.Scope($"iso:{IsolationKey.Encode("tenant-b")}:same-key", "tenant-a");
        Assert.NotEqual(scopeB, spoofedKey);
        Assert.NotEqual(scopeB, IsolationKey.Scope(scopeB, null));
        Assert.NotEqual(IsolationKey.Scope("iso:x", null), IsolationKey.Scope("iso::x", null));
        Assert.Throws<ArgumentException>(() => IsolationKey.Encode(" "));
        Assert.Throws<EncoderFallbackException>(() => IsolationKey.Encode("\ud800"));
        Assert.NotEqual(IsolationKey.DeriveKey(baseKey, "tenant-a"), IsolationKey.DeriveKey(baseKey, "tenant-b"));
        Assert.NotEqual(IsolationKey.PathPrefix("tenant-a"), IsolationKey.PathPrefix("tenant-b"));
    }

    [Fact]
    public async Task CacheManagerScopesValuesLocksRememberAndClearPerIsolationScope()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new Clock();
        var options = TestOptions();
        using var primary = new ArrayCache(clock);
        using var secondary = new ArrayCache(clock);
        var recording = new RecordingCacheDriver(primary);
        var scope = new MutableIsolationScope();
        await using var services = new ServiceCollection()
            .AddSingleton(options)
            .AddKeyedSingleton<ICacheDriver>("array", recording)
            .AddKeyedSingleton<ICacheDriver>("secondary", secondary)
            .BuildServiceProvider();
        var manager = new CacheManager(services, clock, scope);

        await manager.Store().PutAsync("k", "global", TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        Assert.Equal("data:larasharp:testing", recording.LastScope);

        scope.Current = "tenant-a";
        await manager.Store().PutAsync("k", "alpha", TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        await manager.Store("secondary").PutAsync("k", "alpha-2", TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        var lockA = await manager.Store().Lock("shared-lock", TimeSpan.FromMinutes(1)).AcquireAsync(TestContext.Current.CancellationToken);
        await using (lockA!.ConfigureAwait(false))
        {
            var remA = await manager.Store().RememberAsync("rem", TimeSpan.FromMinutes(5), _ => Task.FromResult("val-a"), ct);

            scope.Current = "tenant-b";
            Assert.Null(await manager.Store().GetAsync("k", TestContext.Current.CancellationToken));
            Assert.Null(await manager.Store("secondary").GetAsync("k", TestContext.Current.CancellationToken));
            await manager.Store().PutAsync("k", "beta", TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
            var lockB = await manager.Store().Lock("shared-lock", TimeSpan.FromMinutes(1)).AcquireAsync(TestContext.Current.CancellationToken);
            await using (lockB!.ConfigureAwait(false))
            {
                var remB = await manager.Store().RememberAsync("rem", TimeSpan.FromMinutes(5), _ => Task.FromResult("val-b"), ct);
                Assert.Equal("val-a", remA);
                Assert.Equal("val-b", remB);
            }
        }

        scope.Current = "tenant-a";
        await manager.Store().ClearAsync(TestContext.Current.CancellationToken);
        Assert.Null(await manager.Store().GetAsync("k", TestContext.Current.CancellationToken));

        scope.Current = "tenant-b";
        Assert.Equal("beta", await manager.Store().GetAsync("k", TestContext.Current.CancellationToken));

        scope.Current = null;
        Assert.Equal("global", await manager.Store().GetAsync("k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FilesystemManagerPrefixesPathsDerivesSigningKeyAndSupportsDirectUrls()
    {
        var clock = new Clock();
        var options = TestOptions();
        var backend = new RecordingFilesystemDriver(new MemoryStorage());
        var scope = new MutableIsolationScope();
        await using var services = new ServiceCollection()
            .AddKeyedSingleton<IFilesystemDriver>("array", backend)
            .BuildServiceProvider();
        var manager = new FilesystemManager(services, options.Get<StorageOptions>(), clock, scope);
        var ct = TestContext.Current.CancellationToken;

        await manager.Disk().PutAsync("docs/a.txt", StreamOf("global"), Visibility.Private, ct);
        Assert.Equal("docs/a.txt", backend.LastPutPath);

        scope.Current = "tenant-a";
        var diskA = manager.Disk();
        await diskA.PutAsync("docs/a.txt", StreamOf("alpha"), Visibility.Private, ct);
        Assert.StartsWith("~iso/", backend.LastPutPath, StringComparison.Ordinal);
        Assert.EndsWith("/docs/a.txt", backend.LastPutPath, StringComparison.Ordinal);
        Assert.EndsWith("/" + backend.LastPutPath, diskA.Url("docs/a.txt").AbsoluteUri, StringComparison.Ordinal);
        var signedA = diskA.TemporaryUrl("docs/a.txt", TimeSpan.FromMinutes(5));
        Assert.EndsWith("/" + backend.LastPutPath, signedA.AbsolutePath, StringComparison.Ordinal);
        var directA = diskA.DirectTemporaryUrl("docs/a.txt", TimeSpan.FromMinutes(5));
        Assert.Contains(backend.LastPutPath!, directA.AbsoluteUri, StringComparison.Ordinal);

        scope.Current = "tenant-b";
        var diskB = manager.Disk();
        Assert.False(await diskB.ExistsAsync("docs/a.txt", ct));
        await diskB.PutAsync("docs/a.txt", StreamOf("beta"), Visibility.Private, ct);
        Assert.Null(await diskB.OpenUrlAsync(signedA, ct));
        await diskB.PutAsync("docs/open.txt", StreamOf("open"), Visibility.Public, ct);
        var open = diskB.Url("docs/open.txt");
        var streamB = await diskB.OpenUrlAsync(open, ct);
        Assert.NotNull(streamB);
        await streamB.DisposeAsync();

        scope.Current = "tenant-a";
        var streamA = await diskA.OpenUrlAsync(signedA, ct);
        Assert.NotNull(streamA);
        await using (streamA.ConfigureAwait(false))
        {
            using var reader = new StreamReader(streamA);
            Assert.Equal("alpha", await reader.ReadToEndAsync(ct));
        }

        scope.Current = "tenant-b";
        var longest = new string('a', 1024);
        await Assert.ThrowsAsync<ArgumentException>(() => diskB.ExistsAsync(longest, ct));
        Assert.Throws<ArgumentException>(() => diskB.Url(longest));
        Assert.Null(await diskB.OpenUrlAsync(new Uri(options.Get<StorageOptions>().FileOrigin, "docs/a.txt"), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => diskB.GetAsync("../docs/a.txt", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => diskB.GetAsync("docs/../a.txt", ct));
        scope.Current = null;
        await Assert.ThrowsAsync<ArgumentException>(() => manager.Disk().GetAsync(backend.LastPutPath!, ct));
        Assert.Null(await manager.Disk().OpenUrlAsync(open, ct));
    }

    private static SettingsStore TestOptions() =>
        SettingsStore.FromEnvironment(new Dictionary<string, string>
        {
            ["APP_NAME"] = "larasharp",
            ["APP_ENV"] = "testing",
            ["DB_CONNECTION"] = "sqlite",
            ["DB_DATABASE"] = ":memory:",
            ["QUEUE_CONNECTION"] = "sync",
            ["CACHE_STORE"] = "array",
            ["FILESYSTEM_DISK"] = "array",
            ["FILESYSTEM_KEY"] = new string('a', 64),
            ["FILESYSTEM_URL"] = "https://files.example.test/storage/",
            ["LOG_CHANNEL"] = "null",
            ["LOG_STACK"] = "null",
            ["LOG_LEVEL"] = "info",
            ["LOG_DAILY_DAYS"] = "7",
            ["MAIL_MAILER"] = "log",
            ["RATE_LIMIT_PER_MINUTE"] = "60",
            ["OTEL_ENABLED"] = "false",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317",
        });

    private static MemoryStream StreamOf(string text) => new(Encoding.UTF8.GetBytes(text));

    private sealed class MutableIsolationScope : IIsolationScope
    {
        public string? Current { get; set; }

        public Func<Func<Task>, Task> Capture()
        {
            var captured = Current;
            return work =>
            {
                Current = captured;
                return work();
            };
        }
    }

    private sealed class RecordingCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public string? LastScope { get; private set; }
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            LastScope = operation.Scope;
            return inner.ExecuteAsync(operation, cancellationToken);
        }
        public Task<int> PruneAsync(CancellationToken cancellationToken = default) => inner.PruneAsync(cancellationToken);
    }

    private sealed class RecordingFilesystemDriver(IFilesystemDriver inner) : IFilesystemDriver
    {
        public string? LastPutPath { get; private set; }
        public Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken)
        {
            LastPutPath = path;
            return inner.PutAsync(path, content, visibility, cancellationToken);
        }
        public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) => inner.GetAsync(path, publicOnly, cancellationToken);
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) => inner.ExistsAsync(path, cancellationToken);
        public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) => inner.DeleteAsync(path, cancellationToken);
        public Uri? TemporaryUrl(string path, DateTimeOffset expiresAt) => new($"https://direct.example.test/{path}");
    }
}

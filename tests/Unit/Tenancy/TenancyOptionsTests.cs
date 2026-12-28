using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenancyOptionsTests
{
    [Fact]
    public void DefaultsAreValid()
    {
        var options = new SettingsStore(new Dictionary<string, string>()).Get<TenancyOptions>().Validated();
        Assert.Equal((10, 300d, 5d), (options.DatabaseMaxPoolSize, options.DatabaseIdleTimeout.TotalSeconds, options.CacheLifetime.TotalSeconds));
        Assert.Null(options.Header);
        Assert.Empty(options.NormalizedCentralHosts);
    }

    [Fact]
    public void EveryVariableIsRead()
    {
        var options = Load(new()
        {
            ["TENANCY_DB_PREFIX"] = "customer_",
            ["TENANCY_DB_MAX_POOL_SIZE"] = "4",
            ["TENANCY_DB_IDLE_SECONDS"] = "60",
            ["TENANCY_DB_HOST"] = " db.internal ",
            ["TENANCY_DB_PORT"] = "6432",
            ["TENANCY_DB_USERNAME"] = "tenants",
            ["TENANCY_DB_PASSWORD"] = "hidden",
            ["TENANCY_HEADER"] = "X-Tenant",
            ["TENANCY_CACHE_SECONDS"] = "0",
            ["TENANCY_CACHE_MAX_ENTRIES"] = "50",
            ["TENANCY_CENTRAL_HOSTS"] = "Admin.Example.com, localhost:5000",
            ["TENANCY_SHARED_HOSTS"] = "API.Example.com:8443, api.example.net.",
            ["TENANCY_PAUSE_RETRY_AFTER_SECONDS"] = "90",
            ["TENANCY_SCHEDULE_PARALLELISM"] = "8",
        }).Validated();

        Assert.Equal(("customer_", 4, 60d), (options.DatabasePrefix, options.DatabaseMaxPoolSize, options.DatabaseIdleTimeout.TotalSeconds));
        Assert.Equal(("db.internal", 6432, "tenants", "hidden"), (options.DatabaseHost, options.DatabasePort, options.DatabaseUsername, options.DatabasePassword!.Reveal()));
        Assert.Equal(("X-Tenant", 50), (options.Header, options.MaxCacheEntries));
        Assert.Equal((0d, 90d, 8), (options.CacheLifetime.TotalSeconds, options.PauseRetryAfter.TotalSeconds, options.ScheduleParallelism));
        Assert.Equal(["admin.example.com", "localhost"], options.NormalizedCentralHosts.Order());
        Assert.Equal(["api.example.com", "api.example.net"], options.NormalizedSharedHosts.Order());
        Assert.True(options.IsSharedHost("Api.Example.com:443"));
        Assert.False(options.IsSharedHost("admin.example.com"));
        Assert.False(options.IsSharedHost(null));
    }

    [Fact]
    public void EmptyVariablesKeepTheDefaults()
    {
        var options = Load(new() { ["TENANCY_HEADER"] = "", ["TENANCY_CENTRAL_HOSTS"] = " ", ["TENANCY_SHARED_HOSTS"] = " , ", ["TENANCY_CACHE_SECONDS"] = "" }).Validated();
        Assert.Null(options.Header);
        Assert.Empty(options.NormalizedCentralHosts);
        Assert.Empty(options.NormalizedSharedHosts);
        Assert.Equal(5, options.CacheLifetime.TotalSeconds);
    }

    [Fact]
    public void CodeReplacesTheVariables()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Func<IServiceProvider, Func<Task>, Task>>(static (_, action) => action());
        var settings = Application(new() { ["TENANCY_HEADER"] = "X-Tenant", ["TENANCY_CACHE_SECONDS"] = "9" });
        settings.Change<TenancyOptions>(static (tenancy, _) => tenancy with { Header = "X-Customer" });
        services.AddSingleton(settings);
        new TenancyServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<TenancyOptions>();
        Assert.Equal(("X-Customer", 9d), (options.Header, options.CacheLifetime.TotalSeconds));
    }

    [Fact]
    public void BrokenNumberNamesTheVariable() =>
        Assert.Equal("TENANCY_DB_PORT", Assert.Throws<InvalidDataException>(() => Load(new() { ["TENANCY_DB_PORT"] = "many" })).Message);

    [Fact]
    public void OldSqliteDirectoryVariableIsRefused()
    {
        var error = Assert.Throws<InvalidDataException>(() => Load(new() { ["TENANCY_SQLITE_DIR"] = "storage/tenants" }));
        Assert.Equal("TENANCY_SQLITE_DIR is now DB_SQLITE_DIR.", SettingsError.Describe(error, "is not valid."));
    }

    [Fact]
    public void InvalidSettingsNameTheVariable()
    {
        Check(options => options.DatabasePrefix = "Tenant-", "TENANCY_DB_PREFIX");
        Check(options => options.DatabasePrefix = new string('a', 33), "TENANCY_DB_PREFIX");
        Check(options => options.DatabaseMaxPoolSize = 0, "TENANCY_DB_MAX_POOL_SIZE");
        Check(options => options.DatabaseIdleTimeout = TimeSpan.Zero, "TENANCY_DB_IDLE_SECONDS");
        Check(options => options.DatabasePort = 0, "TENANCY_DB_PORT");
        Check(options => options.DatabasePort = 65536, "TENANCY_DB_PORT");
        Check(options => options.CacheLifetime = TimeSpan.FromSeconds(-1), "TENANCY_CACHE_SECONDS");
        Check(options => options.MaxCacheEntries = 0, "TENANCY_CACHE_MAX_ENTRIES");
        Check(options => options.PauseRetryAfter = TimeSpan.Zero, "TENANCY_PAUSE_RETRY_AFTER_SECONDS");
        Check(options => options.ScheduleParallelism = 0, "TENANCY_SCHEDULE_PARALLELISM");
        Check(options => options.Header = "X Tenant", "TENANCY_HEADER");
        Check(options => options.CentralHosts = ["a b"], "TENANCY_CENTRAL_HOSTS");
        Check(options => options.SharedHosts = ["a b"], "TENANCY_SHARED_HOSTS");
        Check(options => (options.CentralHosts, options.SharedHosts) = (["a.example.com"], ["A.example.com:80"]), "TENANCY_SHARED_HOSTS");

        static void Check(Action<TenancyOptions> change, string name)
        {
            var options = new TenancyOptions { DatabasePassword = new Secret("hidden") };
            change(options);
            Assert.Contains(name, Assert.Throws<InvalidOperationException>(options.Validated).Message, StringComparison.Ordinal);
        }
    }

    private static TenancyOptions Load(Dictionary<string, string> values) => Application(values).Get<TenancyOptions>();

    private static SettingsStore Application(Dictionary<string, string> values)
    {
        using var fixture = new Fixture();
        File.AppendAllLines(fixture.PathName, values.Select(value => $"{value.Key}={value.Value}"));
        return SettingsStore.Load(fixture.PathName);
    }
}

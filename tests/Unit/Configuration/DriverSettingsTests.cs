using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class DriverSettingsTests
{
    public static TheoryData<string, string, string> Drivers => new()
    {
        { "cache", "CACHE_STORE", "array" },
        { "queue", "QUEUE_CONNECTION", "sync" },
        { "queue", "QUEUE_CONNECTION", "redis" },
        { "queue", "QUEUE_CONNECTION", "database" },
        { "queue", "QUEUE_CONNECTION", "null" },
        { "database", "DB_CONNECTION", "sqlite" },
        { "mail", "MAIL_MAILER", "log" },
        { "mail", "MAIL_FAILOVER_MAILERS", "log,array" },
        { "mail", "MAIL_ROUNDROBIN_MAILERS", "array,log" },
        { "logging", "LOG_CHANNEL", "stack" },
        { "logging", "LOG_STACK", "daily,stack" },
        { "broadcasting", "BROADCAST_CONNECTION", "null" },
        { "filesystem", "FILESYSTEM_DISK", "local" },
        { "notifications", "NOTIFICATION_TRANSPORT", "log" },
        { "auth", "AUTH_GUARD", "jwt" },
    };

    [Theory]
    [InlineData("DB_CONNECTION", "sqlite")]
    [InlineData("DB_CONNECTION", "pgsql")]
    [InlineData("QUEUE_CONNECTION", "redis")]
    [InlineData("MAINTENANCE_DRIVER", "file")]
    [InlineData("LOG_STACK", "daily,stderr")]
    [InlineData("MAIL_FAILOVER_MAILERS", "array,log")]
    public void RepositoryMasksUnknownDrivers(string key, string known)
    {
        using var fixture = new Fixture();
        foreach (var value in new[] { known, "canaryValue" })
        {
            var options = SettingsStore.Load(fixture.PathName, new Dictionary<string, string> { [key] = value });
            var services = new ServiceCollection();
            Framework.Bootstrap.FrameworkProviders.Register(services, options, App.Bootstrap.Application.Configure(), []);
            using var provider = services.BuildServiceProvider();
            var masked = provider.GetRequiredService<ConfigRepository>().Masked();
            Assert.Equal(value == known ? known : "***", masked[key]);
        }
    }

    [Theory]
    [MemberData(nameof(Drivers))]
    public async Task ConfigShowUsesTheDriverCatalog(string section, string key, string registered)
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        foreach (var value in new[] { registered, "privateValue" })
        {
            await File.AppendAllTextAsync(fixture.PathName, $"\n{key}={value}\n", token);
            var display = await CookieOptionsTests.ShowSectionAsync(fixture.Root, section, token);
            Assert.Contains($"{key}={(value == registered ? registered : "***")}", display, StringComparison.Ordinal);
            Assert.DoesNotContain("privateValue", display, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("array", "sync", 0)]
    [InlineData("redis", "sync", 1)]
    [InlineData("array", "redis", 1)]
    [InlineData("redis", "redis", 1)]
    public void FinalSelectionControlsRedisHealthAndCredentials(string cache, string queue, int checks)
    {
        using var fixture = new Fixture();
        var options = fixture.Config.Configure(builder =>
        {
            builder.Change<CacheOptions>((_, _) => new(cache));
            builder.Change<QueueOptions>((_, _) => new(queue));
            builder.Change<RedisOptions>((_, _) => new(new Secret("localhost")));
        });
        using var provider = Build(options);
        ConfigurationServiceProvider.CheckSettings(provider, TestContext.Current.CancellationToken);
        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        Assert.Equal(checks, registrations.Count(check => check.Name == "redis"));
        using var missing = Build(options.Configure(builder => builder.Change<RedisOptions>((_, _) => new(null))));
        if (checks == 0)
            ConfigurationServiceProvider.CheckSettings(missing, TestContext.Current.CancellationToken);
        else
            Assert.Equal("REDIS_CONNECTION is required.", Assert.Throws<InvalidDataException>(() =>
                ConfigurationServiceProvider.CheckSettings(missing, TestContext.Current.CancellationToken)).Message);
    }

    [Theory]
    [InlineData("CACHE_STORE")]
    [InlineData("QUEUE_CONNECTION")]
    public void TestHostsRejectAnUnknownDriver(string key)
    {
        var error = Assert.Throws<InvalidDataException>(() => TestApplication.Create().WithEnv(key, "unknown").Build());
        Assert.Contains(key, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DB_QUEUE_RETRY_AFTER", "2147483648")]
    [InlineData("DB_QUEUE_RETRY_AFTER", "abc")]
    [InlineData("DB_QUEUE_AFTER_COMMIT", "1")]
    public void BadQueueValuesNameOnlyTheKey(string key, string value)
    {
        var store = new SettingsStore(new Dictionary<string, string> { [key] = value });
        var error = Assert.Throws<InvalidDataException>(() => store.Get<DatabaseQueueOptions>());
        Assert.StartsWith(key, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("REDIS_QUEUE_RETRY_AFTER", "wrong")]
    [InlineData("DB_QUEUE_AFTER_COMMIT", "wrong")]
    public void UnavailableNamedQueuesIgnoreTheirSettings(string key, string value)
    {
        using var fixture = new Fixture();
        var options = SettingsStore.Load(fixture.PathName, new Dictionary<string, string> { [key] = value });
        using var provider = Build(options);
        ConfigurationServiceProvider.CheckSettings(provider, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task QueueSettingsCountOnlyForADatabaseWithTheSqlOfTheQueue()
    {
        await DatabaseSettingsTests.StartAsync(Options("acme"), includePackages: true, includeAcme: true);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => DatabaseSettingsTests.StartAsync(Options("sqlite"), includePackages: true));
        Assert.StartsWith("DB_QUEUE_RETRY_AFTER", error.Message, StringComparison.Ordinal);

        static SettingsStore Options(string driver) => SettingsStore.FromEnvironment(DatabaseSettingsTests.BaseEnv(
            ("DB_CONNECTION", driver), ("DB_DATABASE", ":memory:"), ("ACME_FILE", ":memory:"), ("DB_QUEUE_RETRY_AFTER", "0")));
    }

    [Theory]
    [InlineData("localhost,password=redisCanaryPassword,unexpected=value")]
    [InlineData("password=redisCanaryPassword")]
    public void MalformedSelectedConnectionNeverRevealsCredentials(string connection)
    {
        using var fixture = new Fixture();
        var options = fixture.Config.Configure(builder =>
        {
            builder.Change<CacheOptions>((_, _) => new("redis"));
            builder.Change<RedisOptions>((_, _) => new(new Secret(connection)));
        });
        using var provider = Build(options);
        var error = Assert.Throws<InvalidDataException>(() =>
            ConfigurationServiceProvider.CheckSettings(provider, TestContext.Current.CancellationToken));
        Assert.Contains("REDIS_CONNECTION", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("redisCanaryPassword", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("   ", 90)]
    public void QueueSettingsPreserveReservationLimitsAndBlankDefaults(string seconds, int expected)
    {
        var settings = new SettingsStore(new Dictionary<string, string>
        {
            ["REDIS_QUEUE_RETRY_AFTER"] = seconds,
            ["REDIS_QUEUE"] = "  ",
            ["REDIS_QUEUE_AFTER_COMMIT"] = "  ",
        });
        var defaults = settings.Get<RedisQueueOptions>().Defaults;
        var connection = defaults.Create("custom", new NullQueueDriver(), "REDIS");
        Assert.Equal("default", connection.Queue);
        Assert.Equal(TimeSpan.FromSeconds(expected), connection.RetryAfter);
        Assert.False(connection.AfterCommit);
    }

    [Theory]
    [InlineData("CACHE_STORE", "")]
    [InlineData("CACHE_STORE", "   ")]
    [InlineData("QUEUE_CONNECTION", "")]
    [InlineData("QUEUE_CONNECTION", "   ")]
    public void RequiredDriversCanBeSuppliedInCodeAfterReading(string key, string value)
    {
        var settings = new SettingsStore(new Dictionary<string, string> { [key] = value });
        var services = new ServiceCollection().AddSingleton(settings);
        new CacheServiceProvider().Register(services);
        new QueueServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var cache = settings.Get<CacheOptions>();
        var queue = settings.Get<QueueOptions>();
        Assert.Equal("CACHE_STORE is required.", Assert.Throws<InvalidDataException>(() => cache.Check(provider)).Message);
        Assert.Equal("QUEUE_CONNECTION is required.", Assert.Throws<InvalidDataException>(() => queue.Check(provider)).Message);
        settings.Change<CacheOptions>((_, _) => new("array"));
        settings.Change<QueueOptions>((_, _) => new("sync"));
        ConfigurationServiceProvider.CheckSettings(provider, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void TheRepositoryHonorsASecretReadAfterRegistration()
    {
        using var fixture = new Fixture();
        var options = SettingsStore.Load(fixture.PathName, new Dictionary<string, string> { ["REDIS_CONNECTION"] = "private-host" });
        using var provider = Build(options);
        Assert.Equal("***", provider.GetRequiredService<ConfigRepository>().Masked()["REDIS_CONNECTION"]);
    }

    [Fact]
    public void ThirdPartyDriversCanRegisterTheirOwnSettings()
    {
        using var fixture = new Fixture();
        var options = fixture.Config.Configure(builder =>
        {
            builder.Change<CacheOptions>((_, _) => new("sample"));
            builder.Change<QueueOptions>((_, _) => new("sample"));
            builder.Change<SampleSettings>((_, _) => new("sample", 42, null));
        });
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new CacheServiceProvider().Register(services);
        new QueueServiceProvider().Register(services);
        services.AddSettings<SampleSettings>();
        services.AddKeyedSingleton("sample", new Uri("https://example.test"));
        services.AddKeyedSingleton<ICacheDriver>("sample", (provider, _) => new SampleCache(provider.GetRequiredService<SampleSettings>()));
        services.AddSingleton(provider => new QueueConnection("sample", new SampleQueue(provider.GetRequiredService<SampleSettings>())));
        using var provider = services.BuildServiceProvider();
        ConfigurationServiceProvider.CheckSettings(provider, TestContext.Current.CancellationToken);
        Assert.Equal(42, provider.GetRequiredService<SampleSettings>().Port);
        Assert.Equal(42, Assert.IsType<SampleCache>(provider.GetRequiredKeyedService<ICacheDriver>("sample")).Port);
        Assert.Equal(42, Assert.IsType<SampleQueue>(provider.GetServices<QueueConnection>().Single(item => item.Name == "sample").Driver).Port);
    }

    [Fact]
    public async Task RepositoryHidesDriversWithoutDeclarations()
    {
        await using var app = TestApplication.Create().WithEnv("DB_CONNECTION", "privateDriver").Build();
        Assert.Equal("***", app.Services.GetRequiredService<ConfigRepository>().Masked()["DB_CONNECTION"]);
    }

    [Theory]
    [InlineData("AUTH_GUARD")]
    [InlineData("DB_CONNECTION")]
    [InlineData("MAINTENANCE_DRIVER")]
    [InlineData("LOG_STACK")]
    [InlineData("MAIL_FAILOVER_MAILERS")]
    public void StandaloneRepositoryHidesDriverInputs(string key)
    {
        var store = new SettingsStore(new Dictionary<string, string> { [key] = "privateDriver" });
        Assert.Equal("***", new ConfigRepository(store).Masked()[key]);
    }

    private sealed class SampleQueue(SampleSettings settings) : NullQueueDriver
    {
        public int Port => settings.Port;
    }

    private sealed class SampleCache(SampleSettings settings) : ICacheDriver
    {
        public int Port => settings.Port;
        public Framework.Foundation.Contracts.StoreReach Reach => Framework.Foundation.Contracts.StoreReach.Process;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            Task.FromResult<CacheEntry?>(null);
    }

    private static ServiceProvider Build(SettingsStore options)
    {
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new RedisServiceProvider().Register(services);
        new RedisCacheServiceProvider().Register(services);
        new RedisQueueServiceProvider().Register(services);
        new DatabaseQueueServiceProvider().Register(services);
        new CacheServiceProvider().Register(services);
        new QueueServiceProvider().Register(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void ErrorsThatFollowFromAMissingDriverDoNotReplaceDriverErrors()
    {
        var services = new ServiceCollection();
        foreach (var error in new Exception[]
        {
            SettingsError.UnregisteredDriver("CACHE_STORE", "unknown"),
            new InvalidOperationException("No cache."),
            SettingsError.UnregisteredDriver("AUTH_GUARD", "unknown"),
        })
            services.AddSingleton(new SettingsCheck(typeof(DriverSettingsTests), _ => throw error));
        using var provider = services.BuildServiceProvider();
        var shown = Assert.Throws<InvalidDataException>(() =>
            ConfigurationServiceProvider.CheckSettings(provider, TestContext.Current.CancellationToken));
        Assert.Equal(["CACHE_STORE", "AUTH_GUARD"], shown.Message.Split(Environment.NewLine).Select(line => line.Split(' ')[0]));
    }
}

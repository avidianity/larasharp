using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class RedisSettingsTests
{
    private const string Malformed = "localhost,password=abc,CANARY==";

    [Fact]
    public async Task NamedConnectionsDiscardUnsafeParserErrors()
    {
        var manager = new RedisManager(new RedisConnectionOptions("default", Malformed));
        await using var lifetime = manager.ConfigureAwait(true);
        var error = Assert.Throws<InvalidDataException>(() => manager.Connection());
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("CANARY", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "REDIS_CONNECTION is required.")]
    [InlineData(Malformed, "REDIS_CONNECTION must contain a valid server address and connection options.")]
    public void BroadcastingChecksBeforeResolvingTheDriver(string connection, string expected)
    {
        var builder = TestApplication.Create().WithEnv("BROADCAST_CONNECTION", "redis").WithEnv("REDIS_CONNECTION", connection)
            .ConfigureServices(services =>
            {
                var options = (ApplicationOptions)services.Last(item => item.ServiceType == typeof(ApplicationOptions)).ImplementationInstance!;
                new RedisServiceProvider(options).Register(services);
                new RedisBroadcastingServiceProvider().Register(services);
            });
        var error = Assert.Throws<InvalidDataException>(() => builder.Build());
        Assert.Equal(expected, error.Message);
        Assert.DoesNotContain("CANARY", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("REDIS_CONNECTION", "localhost:6379,passw0rd=CANARY", "***")]
    [InlineData("OTHER_CONNECTION", "host=x;custom=CANARY", "***")]
    [InlineData("QUEUE_CONNECTION", "redis", "redis")]
    [InlineData("DB_CONNECTION", "pgsql", "pgsql")]
    [InlineData("OTHER_CONNECTION", "localhost:6379", "localhost:6379")]
    public void RepositoryMasksConnectionOptionsBeforeSettingsAreRead(string key, string value, string expected)
    {
        using var fixture = new Fixture();
        var standalone = new ConfigRepository([new(key, value)]);
        Assert.Equal(expected, standalone.Masked()[key]);
        var variables = new Dictionary<string, string> { [key] = value };
        var loaded = new ConfigRepository(ApplicationOptions.Load(fixture.PathName, variables));
        Assert.Equal(expected, loaded.Masked()[key]);
    }

    [Theory]
    [InlineData("CACHE_STORE")]
    [InlineData("QUEUE_CONNECTION")]
    public void StandaloneRedisProviderOffersSettingsToDrivers(string key)
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string>
        {
            [key] = "redis",
            ["REDIS_CONNECTION"] = "localhost",
        });
        var services = new ServiceCollection();
        new RedisServiceProvider(options).Register(services);
        new RedisCacheServiceProvider().Register(services);
        new RedisQueueServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        Assert.Single(provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations, check => check.Name == "redis");
    }
}

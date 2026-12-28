using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Queue;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

/// <summary>Creates the queue backends as an application does, and looks at the names that they store.</summary>
[Trait("Category", "Integration")]
public sealed class InstanceSettingTests
{
    private static readonly JobPayload Payload = new() { Id = Guid.CreateVersion7(), Job = "job", Data = "{}" };

    private static CancellationToken Token => Harness.Token;

    [Theory]
    [InlineData("", "default")]
    [InlineData("cell-a", "cell-a:default")]
    public Task DatabaseQueuesCarryTheInstanceOnlyWhenItIsSet(string instance, string stored) => Harness.RunAsync(Harness.Database, async harness =>
    {
        var services = harness.Central!.AddTo(new ServiceCollection());
        var provider = Build(services, harness, instance);
        await using var lifetime = provider.ConfigureAwait(true);
        var backend = new DatabaseQueueBackend();

        await PushAsync(backend, provider).ConfigureAwait(true);
        await backend.CreateFailedStore(provider)!
            .LogAsync(new FailedJob(Guid.CreateVersion7(), "database", "default", Payload, "error", harness.Time.GetUtcNow()), Token).ConfigureAwait(true);

        var command = harness.DataSource!.CreateCommand("select j.queue || ' ' || f.queue from framework.jobs j cross join framework.failed_jobs f");
        await using var disposal = command.ConfigureAwait(true);
        Assert.Equal($"{stored} {stored}", await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
    });

    [Theory]
    [InlineData("", "local")]
    [InlineData("cell-a", "local@cell-a")]
    public Task RedisQueuesCarryTheInstanceOnlyWhenItIsSet(string instance, string scope) => Harness.RunAsync(Harness.Redis, async harness =>
    {
        var redis = await ConnectionMultiplexer.ConnectAsync(Harness.Setting("DRIVER_REDIS")).ConfigureAwait(true);
        await using var connection = redis.ConfigureAwait(true);
        var provider = Build(new ServiceCollection().AddSingleton(redis), harness, instance);
        await using var lifetime = provider.ConfigureAwait(true);

        await PushAsync(new RedisQueueBackend(), provider).ConfigureAwait(true);

        Assert.True(await harness.RedisDatabase!.KeyExistsAsync($"{harness.Schema}:{scope}:queues:{{default}}").ConfigureAwait(true));
    });

    [Fact]
    public Task RedisLocksSurviveChangingInstanceAndDefaultQueue() => Harness.RunAsync(Harness.Redis, async harness =>
    {
        var first = Build(new ServiceCollection(), harness, "blue", "redis");
        await using var firstLifetime = first.ConfigureAwait(true);
        var second = Build(new ServiceCollection(), harness, "green", "sync");
        await using var secondLifetime = second.ConfigureAwait(true);
        var left = Assert.IsType<RedisScriptStore>(first.GetRequiredService<IAtomicStore>());
        var right = Assert.IsType<RedisScriptStore>(second.GetRequiredService<IAtomicStore>());
        var ttl = TimeSpan.FromMinutes(1);
        Assert.True(await left.LockAsync("shared", "owner", ttl, Token).ConfigureAwait(true));
        Assert.False(await right.LockAsync("shared", "other", ttl, Token).ConfigureAwait(true));
        await right.UnlockAsync("shared", "owner", Token).ConfigureAwait(true);
        Assert.True(await left.LockAsync("shared", "next", ttl, Token).ConfigureAwait(true));
    });

    private static Task PushAsync(IQueueBackend backend, IServiceProvider services) =>
        backend.CreateConnection(services)!.Driver.PushAsync(Payload, TimeSpan.Zero, Token);

    private static ServiceProvider Build(IServiceCollection services, Harness harness, string instance, string? queue = null)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\nAPP_NAME={harness.Schema}\nAPP_INSTANCE={instance}\n");
        if (queue is not null)
            File.AppendAllText(fixture.PathName, $"\nQUEUE_CONNECTION={queue}\nREDIS_CONNECTION={Harness.Setting("DRIVER_REDIS")}\n");
        services.AddSingleton(SettingsStore.Load(fixture.PathName));
        if (queue is not null)
        {
            new RedisServiceProvider().Register(services);
            new RedisQueueServiceProvider().Register(services);
        }
        if (instance is "cell-a" or "blue")
            services.AddSingleton(new AppOptions("Demo", "testing"));
        return services
            .AddSingleton<TimeProvider>(harness.Time)
            .BuildServiceProvider();
    }
}

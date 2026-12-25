using Larasharp.Framework.Configuration;
using Larasharp.Framework.Queue;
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
        var services = new ServiceCollection().AddSingleton(harness.DataSource!);
        var provider = Build(services, harness, instance);
        await using var lifetime = provider.ConfigureAwait(true);
        var backend = new PostgresQueueBackend();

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

    private static Task PushAsync(IQueueBackend backend, IServiceProvider services) =>
        backend.CreateConnection(services)!.Driver.PushAsync(Payload, services.GetRequiredService<TimeProvider>().GetUtcNow(), Token);

    private static ServiceProvider Build(IServiceCollection services, Harness harness, string instance)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\nAPP_NAME={harness.Schema}\nAPP_INSTANCE={instance}\n");
        return services
            .AddSingleton(ApplicationOptions.Load(fixture.PathName))
            .AddSingleton<TimeProvider>(harness.Time)
            .BuildServiceProvider();
    }
}

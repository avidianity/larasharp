using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Support;
using StackExchange.Redis;
using System.Reflection;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public class RedisQueueDriverTests : DispatchProxy
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly List<string> singleKeys = [];
    private readonly List<string[]> multiKeys = [];
    private bool removeResult = true;
    private RedisValue popValue = RedisValue.Null;

    [Fact]
    public async Task UsesRedisClusterHashTagsForAllQueueKeys()
    {
        var (driver, recorder, reserved) = CreateFixture();

        await driver.PushAsync(reserved.Payload, TimeSpan.Zero, Token);
        await driver.PushAsync(reserved.Payload, TimeSpan.FromSeconds(10), Token);
        _ = await driver.PopAsync(["emails"], TimeSpan.FromSeconds(30), Token);
        await driver.DeleteAsync(reserved, Token);
        await driver.ReleaseAsync(reserved, TimeSpan.FromSeconds(5), Token);
        await driver.PostponeAsync(reserved, TimeSpan.FromSeconds(5), Token);
        _ = await driver.SizeAsync("emails", Token);
        await driver.ClearAsync("emails", Token);

        const string ready = "app:queues:{emails}";
        const string delayed = "app:queues:{emails}:delayed";
        const string reservedKey = "app:queues:{emails}:reserved";

        Assert.Equal([ready, delayed, reservedKey], recorder.singleKeys);
        Assert.Equal(
            [
                [ready, delayed, reservedKey],
                [ready, reservedKey],
                [delayed, reservedKey],
                [delayed, reservedKey],
                [ready, delayed, reservedKey],
                [ready, delayed, reservedKey],
            ],
            recorder.multiKeys);
    }

    [Fact]
    public async Task DeleteOwnedReportsWhetherReservationWasRemoved()
    {
        var (driver, recorder, reserved) = CreateFixture();

        recorder.removeResult = true;
        Assert.True(await driver.DeleteOwnedAsync(reserved, Token));

        recorder.removeResult = false;
        Assert.False(await driver.DeleteOwnedAsync(reserved, Token));
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task PopWrapsCorruptOuterJsonInSentinelPayload(string raw)
    {
        var (driver, recorder, _) = CreateFixture();
        recorder.popValue = raw;

        var reserved = await driver.PopAsync(["emails"], TimeSpan.FromSeconds(30), Token);

        Assert.NotNull(reserved);
        Assert.Equal("__corrupt_payload__", reserved.Payload.Job);
        Assert.Equal(raw, reserved.Payload.Data);
        Assert.Equal(raw, reserved.Raw);
        Assert.Equal("emails", reserved.Payload.Queue);
        Assert.Equal(1, reserved.Payload.Attempts);
        Assert.Equal(1, reserved.Payload.MaxTries);
        Assert.NotEqual(Guid.Empty, reserved.Payload.Id);
    }

    [Fact]
    public async Task HonoursPreCancelledTokenBeforeCallingRedis()
    {
        var (driver, recorder, reserved) = CreateFixture();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => driver.PushAsync(reserved.Payload, TimeSpan.Zero, cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => driver.PopAsync(["emails"], TimeSpan.FromSeconds(30), cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => driver.DeleteAsync(reserved, cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => driver.DeleteOwnedAsync(reserved, cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => driver.ReleaseAsync(reserved, TimeSpan.Zero, cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => driver.SizeAsync("emails", cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => driver.ClearAsync("emails", cts.Token));
        Assert.Empty(recorder.singleKeys);
        Assert.Empty(recorder.multiKeys);
    }

    [Fact]
    public void MigrateLuaBoundsEachMigrationBatchAndRemovesOnlyMigratedItems()
    {
        var script = QueueLua.Text("migrate.lua");
        Assert.Contains("'LIMIT', 0, 100", script, StringComparison.Ordinal);
        Assert.Contains("redis.call('zrem'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("zremrangebyscore", script, StringComparison.Ordinal);
    }

    private static (RedisQueueDriver Driver, RedisQueueDriverTests Recorder, ReservedJob Reserved) CreateFixture()
    {
        var clock = new Clock();
        clock.Freeze(FixedNow);
        var database = Create<IDatabase, RedisQueueDriverTests>();
        var recorder = (RedisQueueDriverTests)(object)database;
        var payload = new JobPayload
        {
            Id = Guid.NewGuid(),
            Job = "example",
            Data = "{}",
            Queue = "emails",
            CreatedAt = FixedNow,
        };
        var reserved = new ReservedJob(payload, PayloadJson.Write(payload), 0, FixedNow);
        return (new RedisQueueDriver(database, clock, "app:queues:"), recorder, reserved);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null || args is null)
            throw new NotSupportedException("Unexpected IDatabase call.");

        switch (targetMethod.Name)
        {
            case nameof(IDatabase.ListRightPushAsync):
                singleKeys.Add(((RedisKey)args[0]!).ToString());
                return Task.FromResult(1L);
            case nameof(IDatabase.SortedSetAddAsync):
                singleKeys.Add(((RedisKey)args[0]!).ToString());
                return Task.FromResult(true);
            case nameof(IDatabase.SortedSetRemoveAsync):
                singleKeys.Add(((RedisKey)args[0]!).ToString());
                return Task.FromResult(removeResult);
            case nameof(IDatabase.ScriptEvaluateAsync):
                return HandleScript(args);
            case nameof(IDatabase.KeyDeleteAsync):
            {
                var keys = args.OfType<RedisKey[]>().First();
                multiKeys.Add([.. keys.Select(key => key.ToString())]);
                return Task.FromResult((long)keys.Length);
            }
            default:
                throw new NotSupportedException($"Unexpected IDatabase call: {targetMethod.Name}");
        }
    }

    private Task<RedisResult> HandleScript(object?[] args)
    {
        var keys = args.OfType<RedisKey[]>().First();
        multiKeys.Add([.. keys.Select(key => key.ToString())]);
        var script = (string)args[0]!;
        if (script.Contains("llen", StringComparison.Ordinal))
            return Task.FromResult(RedisResult.Create(0L));
        if (script.Contains("lpop", StringComparison.Ordinal))
            return Task.FromResult(RedisResult.Create(popValue));
        return Task.FromResult(RedisResult.Create(RedisValue.Null));
    }
}

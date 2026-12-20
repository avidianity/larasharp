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
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly List<string> singleKeys = [];
    private readonly List<string[]> multiKeys = [];

    [Fact]
    public async Task UsesRedisClusterHashTagsForAllQueueKeys()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var clock = new Clock();
        clock.Freeze(now);
        var driver = CreateDriver(clock, "app:queues:", out var recorder);
        var payload = new JobPayload
        {
            Id = Guid.NewGuid(),
            Job = "example",
            Data = "{}",
            Queue = "emails",
            CreatedAt = now,
        };
        var reserved = new ReservedJob(payload, PayloadJson.Write(payload), 0, now);

        await driver.PushAsync(payload, now, Token);
        await driver.PushAsync(payload, now.AddSeconds(10), Token);
        _ = await driver.PopAsync(["emails"], TimeSpan.FromSeconds(30), Token);
        await driver.DeleteAsync(reserved, Token);
        await driver.ReleaseAsync(reserved, now.AddSeconds(5), Token);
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
                [ready, delayed, reservedKey],
                [ready, delayed, reservedKey],
            ],
            recorder.multiKeys);
    }

    private static RedisQueueDriver CreateDriver(TimeProvider clock, string prefix, out RedisQueueDriverTests recorder)
    {
        var database = Create<IDatabase, RedisQueueDriverTests>();
        recorder = (RedisQueueDriverTests)(object)database;
        return new RedisQueueDriver(database, clock, prefix);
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
            case nameof(IDatabase.SortedSetRemoveAsync):
                singleKeys.Add(((RedisKey)args[0]!).ToString());
                return Task.FromResult(true);
            case nameof(IDatabase.ScriptEvaluateAsync):
            {
                var keys = args.OfType<RedisKey[]>().First();
                multiKeys.Add([.. keys.Select(key => key.ToString())]);
                var script = (string)args[0]!;
                if (script.Contains("llen", StringComparison.Ordinal))
                    return Task.FromResult(RedisResult.Create(0L));
                return Task.FromResult(RedisResult.Create(RedisValue.Null));
            }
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
}

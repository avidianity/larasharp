using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using StackExchange.Redis;
using System.Text.Json;

namespace Larasharp.Framework.Queue.Drivers;

/// <summary>
/// The <c>redis</c> driver, using Laravel's layout: a ready list, a delayed sorted set and a reserved sorted set per queue.
/// It cannot join a PostgreSQL transaction, so <see cref="QueueManager"/> defers its pushes until the commit.
/// A crash between that commit and the push loses the job, which is the accepted Laravel trade-off.
/// </summary>
public sealed class RedisQueueDriver : IQueueDriver
{
    private readonly Func<IDatabase> database;
    private readonly TimeProvider time;
    private readonly string prefix;

    public RedisQueueDriver(IDatabase redis, TimeProvider time, string prefix = "queues:")
        : this(() => redis, time, prefix)
    {
    }

    internal RedisQueueDriver(Func<IDatabase> database, TimeProvider time, string prefix)
    {
        this.database = database;
        this.time = time;
        this.prefix = prefix;
    }

    /// <inheritdoc />
    public StoreReach Reach => StoreReach.Everywhere;

    /// <inheritdoc />
    public bool JoinsTransactions => false;

    /// <inheritdoc />
    public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        cancellationToken.ThrowIfCancellationRequested();
        var raw = PayloadJson.Write(payload);
        return availableAt > time.GetUtcNow()
            ? database().SortedSetAddAsync(Delayed(payload.Queue), raw, availableAt.ToUnixTimeMilliseconds())
            : database().ListRightPushAsync(Ready(payload.Queue), raw);
    }

    /// <inheritdoc />
    public async Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queues);
        cancellationToken.ThrowIfCancellationRequested();
        var redis = database();
        var now = time.GetUtcNow();
        foreach (var queue in queues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await redis.ScriptEvaluateAsync(QueueLua.Text("migrate.lua"),
                [Ready(queue), Delayed(queue), Reserved(queue)], [now.ToUnixTimeMilliseconds()]).ConfigureAwait(false);
            var reserved = await redis.ScriptEvaluateAsync(QueueLua.Text("pop.lua"),
                [Ready(queue), Reserved(queue)], [(now + retryAfter).ToUnixTimeMilliseconds()]).ConfigureAwait(false);
            if (!reserved.IsNull)
            {
                var raw = (string)reserved!;
                return new ReservedJob(ParsePayload(raw, queue, now), raw, 0, now);
            }
        }
        return null;
    }

    /// <inheritdoc />
    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) =>
        DeleteOwnedAsync(job, cancellationToken);

    /// <inheritdoc />
    public Task<bool> DeleteOwnedAsync(ReservedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();
        return database().SortedSetRemoveAsync(Reserved(job.Payload.Queue), job.Raw);
    }

    /// <inheritdoc />
    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        MoveToDelayedAsync("release.lua", job, availableAt, cancellationToken);

    /// <inheritdoc />
    public Task PostponeAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        MoveToDelayedAsync("postpone.lua", job, availableAt, cancellationToken);

    /// <inheritdoc />
    public async Task<long> SizeAsync(string queue, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return (long)await database().ScriptEvaluateAsync(QueueLua.Text("size.lua"),
            [Ready(queue), Delayed(queue), Reserved(queue)]).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task ClearAsync(string queue, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return database().KeyDeleteAsync([Ready(queue), Delayed(queue), Reserved(queue)]);
    }

    private Task<RedisResult> MoveToDelayedAsync(string script, ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();
        var queue = job.Payload.Queue;
        return database().ScriptEvaluateAsync(QueueLua.Text(script),
            [Delayed(queue), Reserved(queue)], [job.Raw, availableAt.ToUnixTimeMilliseconds()]);
    }

    private static JobPayload ParsePayload(string raw, string queue, DateTimeOffset now)
    {
        try
        {
            return PayloadJson.Read(raw);
        }
        catch (JsonException)
        {
            return new JobPayload
            {
                Id = Guid.CreateVersion7(now),
                Job = "__corrupt_payload__",
                Data = raw,
                Queue = queue,
                Attempts = 1,
                MaxTries = 1,
                CreatedAt = now,
            };
        }
    }

    private RedisKey Ready(string queue) => $"{prefix}{{{queue}}}";

    private RedisKey Delayed(string queue) => $"{prefix}{{{queue}}}:delayed";

    private RedisKey Reserved(string queue) => $"{prefix}{{{queue}}}:reserved";
}

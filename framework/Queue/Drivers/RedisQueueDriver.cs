using Larasharp.Framework.Queue.Contracts;
using StackExchange.Redis;

namespace Larasharp.Framework.Queue.Drivers;

/// <summary>
/// The <c>redis</c> driver, using Laravel's layout: a ready list, a delayed sorted set and a reserved sorted set per queue.
/// It cannot join a PostgreSQL transaction, so <see cref="Queue"/> defers its pushes until the commit.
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
    public bool JoinsTransactions => false;

    /// <inheritdoc />
    public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var raw = PayloadJson.Write(payload);
        return availableAt > time.GetUtcNow()
            ? database().SortedSetAddAsync(Delayed(payload.Queue), raw, availableAt.ToUnixTimeMilliseconds())
            : database().ListRightPushAsync(Ready(payload.Queue), raw);
    }

    /// <inheritdoc />
    public async Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queues);
        var redis = database();
        var now = time.GetUtcNow();
        foreach (var queue in queues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await redis.ScriptEvaluateAsync(QueueSql.Text("migrate.lua"),
                [Ready(queue), Delayed(queue), Reserved(queue)], [now.ToUnixTimeMilliseconds()]).ConfigureAwait(false);
            var reserved = await redis.ScriptEvaluateAsync(QueueSql.Text("pop.lua"),
                [Ready(queue), Reserved(queue)], [(now + retryAfter).ToUnixTimeMilliseconds()]).ConfigureAwait(false);
            if (!reserved.IsNull)
            {
                var raw = (string)reserved!;
                return new ReservedJob(PayloadJson.Read(raw), raw, 0, now);
            }
        }
        return null;
    }

    /// <inheritdoc />
    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return database().SortedSetRemoveAsync(Reserved(job.Payload.Queue), job.Raw);
    }

    /// <inheritdoc />
    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var queue = job.Payload.Queue;
        return database().ScriptEvaluateAsync(QueueSql.Text("release.lua"),
            [Delayed(queue), Reserved(queue)], [job.Raw, availableAt.ToUnixTimeMilliseconds()]);
    }

    /// <inheritdoc />
    public async Task<long> SizeAsync(string queue, CancellationToken cancellationToken)
    {
        var redis = database();
        var ready = await redis.ListLengthAsync(Ready(queue)).ConfigureAwait(false);
        var delayed = await redis.SortedSetLengthAsync(Delayed(queue)).ConfigureAwait(false);
        return ready + delayed + await redis.SortedSetLengthAsync(Reserved(queue)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task ClearAsync(string queue, CancellationToken cancellationToken) =>
        database().KeyDeleteAsync([Ready(queue), Delayed(queue), Reserved(queue)]);

    private RedisKey Ready(string queue) => $"{prefix}{queue}";

    private RedisKey Delayed(string queue) => $"{prefix}{queue}:delayed";

    private RedisKey Reserved(string queue) => $"{prefix}{queue}:reserved";
}

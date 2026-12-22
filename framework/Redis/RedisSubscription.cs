using System.Threading.Channels;
using StackExchange.Redis;

namespace Larasharp.Framework.Redis;

internal sealed class RedisSubscription : IAsyncDisposable
{
    private static readonly AsyncLocal<RedisSubscription?> ActivePump = new();

    private readonly string connectionName;
    private readonly string commandName;
    private readonly ISubscriber subscriber;
    private readonly List<(RedisChannel Channel, Action<RedisChannel, RedisValue> Callback)> bindings;
    private readonly Channel<(string Channel, string Message)> queue;
    private readonly Task pumpTask;
    private int disposed;

    private RedisSubscription(
        string connectionName,
        string commandName,
        ISubscriber subscriber,
        List<(RedisChannel Channel, Action<RedisChannel, RedisValue> Callback)> bindings,
        Channel<(string Channel, string Message)> queue,
        Func<string, string, Task> handler)
    {
        this.connectionName = connectionName;
        this.commandName = commandName;
        this.subscriber = subscriber;
        this.bindings = bindings;
        this.queue = queue;
        pumpTask = PumpAsync(handler);
    }

    internal static async Task<IAsyncDisposable> CreateAsync(
        string connectionName,
        int database,
        string keyPrefix,
        ISubscriber subscriber,
        IEnumerable<string> targets,
        bool pattern,
        Func<string, string, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(handler);

        var uniqueTargets = CollectTargets(targets);
        var command = pattern ? "PSUBSCRIBE" : "SUBSCRIBE";

        return await RedisTelemetry.ExecuteAsync(connectionName, database, command, async () =>
        {
            var queue = Channel.CreateUnbounded<(string Channel, string Message)>(
                new UnboundedChannelOptions { SingleReader = true });
            var bindings = new List<(RedisChannel Channel, Action<RedisChannel, RedisValue> Callback)>(uniqueTargets.Length);

            try
            {
                foreach (var target in uniqueTargets)
                {
                    var redisChannel = pattern
                        ? RedisChannel.Pattern(keyPrefix + target)
                        : RedisChannel.Literal(keyPrefix + target);
                    Action<RedisChannel, RedisValue> callback = (actual, payload) =>
                    {
                        var logical = pattern ? StripPrefix(actual.ToString(), keyPrefix) : target;
                        queue.Writer.TryWrite((logical, payload.ToString()));
                    };
                    await subscriber.SubscribeAsync(redisChannel, callback).ConfigureAwait(false);
                    bindings.Add((redisChannel, callback));
                }
            }
            catch
            {
                await UnsubscribeAllAsync(subscriber, bindings).ConfigureAwait(false);
                queue.Writer.TryComplete();
                throw;
            }

            return (IAsyncDisposable)new RedisSubscription(connectionName, command, subscriber, bindings, queue, handler);
        }).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        try
        {
            await UnsubscribeAllAsync(subscriber, bindings).ConfigureAwait(false);
        }
        finally
        {
            queue.Writer.TryComplete();
            if (!ReferenceEquals(ActivePump.Value, this))
                await pumpTask.ConfigureAwait(false);
        }
    }

    private async Task PumpAsync(Func<string, string, Task> handler)
    {
        ActivePump.Value = this;
        try
        {
            await foreach (var item in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await DispatchAsync(handler, item.Channel, item.Message).ConfigureAwait(false);
            }
        }
        finally
        {
            ActivePump.Value = null;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Pub/sub message handler failures are recorded to telemetry without terminating the subscription loop.")]
    private async Task DispatchAsync(Func<string, string, Task> handler, string channel, string message)
    {
        try
        {
            await handler(channel, message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RedisTelemetry.RecordError(connectionName, commandName, ex);
        }
    }

    private static string[] CollectTargets(IEnumerable<string> targets)
    {
        var list = RedisCommandHelpers.CollectDistinctNonEmpty(targets);
        if (list.Length == 0)
            throw new ArgumentException("At least one channel or pattern is required.", nameof(targets));
        return list;
    }

    private static string StripPrefix(string rawChannel, string keyPrefix) =>
        keyPrefix.Length > 0 && rawChannel.StartsWith(keyPrefix, StringComparison.Ordinal)
            ? rawChannel[keyPrefix.Length..]
            : rawChannel;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Collects unsubscribe failures across all channels before rethrowing.")]
    private static async Task UnsubscribeAllAsync(
        ISubscriber subscriber,
        List<(RedisChannel Channel, Action<RedisChannel, RedisValue> Callback)> bindings)
    {
        List<Exception>? errors = null;
        foreach (var (channel, callback) in bindings)
        {
            try
            {
                await subscriber.UnsubscribeAsync(channel, callback).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                errors ??= [];
                errors.Add(ex);
            }
        }

        if (errors is { Count: 1 })
            throw errors[0];
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
    }
}

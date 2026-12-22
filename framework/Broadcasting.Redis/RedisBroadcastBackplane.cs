using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Redis.Contracts;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Redis pub/sub backplane for fanning out built-in WebSocket hub events across nodes.</summary>
public sealed class RedisBroadcastBackplane : IBroadcastBackplane
{
    public const string DefaultChannel = "larasharp:broadcast:backplane";

    private readonly IRedisConnection redis;
    private readonly string channelName;

    public RedisBroadcastBackplane(IRedisConnection redis, string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(redis);
        ArgumentNullException.ThrowIfNull(prefix);
        this.redis = redis;
        channelName = prefix + DefaultChannel;
    }

    /// <inheritdoc />
    public async Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        var payload = JsonSerializer.Serialize(message, BroadcastPayloadBuilder.JsonOptions);
        await redis.PublishAsync(channelName, payload).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IAsyncDisposable> SubscribeAsync(
        Func<BroadcastBackplaneMessage, Task> handler,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handler);
        cancellationToken.ThrowIfCancellationRequested();
        return redis.SubscribeAsync(channelName, (_, raw) =>
        {
            BroadcastBackplaneMessage? message;
            try
            {
                message = JsonSerializer.Deserialize<BroadcastBackplaneMessage>(raw, BroadcastPayloadBuilder.JsonOptions);
            }
            catch (JsonException)
            {
                return Task.CompletedTask;
            }
            return message is null ? Task.CompletedTask : handler(message);
        });
    }
}

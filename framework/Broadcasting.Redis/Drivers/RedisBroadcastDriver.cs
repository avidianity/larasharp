using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Redis.Contracts;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Publishes broadcast events to Redis pub/sub channels.</summary>
public sealed class RedisBroadcastDriver : IBroadcastDriver
{
    private readonly IRedisConnection redis;
    private readonly string prefix;
    private readonly IIsolationScope isolation;
    private readonly IBroadcastEncrypter? encrypter;

    public RedisBroadcastDriver(
        IRedisConnection redis, string prefix = "", IIsolationScope? isolationScope = null, IBroadcastEncrypter? encrypter = null)
    {
        ArgumentNullException.ThrowIfNull(redis);
        ArgumentNullException.ThrowIfNull(prefix);
        this.redis = redis;
        this.prefix = prefix;
        isolation = isolationScope ?? NullIsolationScope.Instance;
        this.encrypter = encrypter;
    }

    /// <inheritdoc />
    public string Name => "redis";

    /// <inheritdoc />
    public async Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channels);
        BroadcastPayloadBuilder.ValidateEventName(eventName);
        ArgumentNullException.ThrowIfNull(payload);
        if (channels.Count == 0)
            return;
        BroadcastDelivery.RequireEncrypter(channels, encrypter);

        var envelope = new Dictionary<string, object?>(3, StringComparer.Ordinal)
        {
            ["event"] = eventName,
            ["data"] = payload,
            ["socket"] = socketId,
        };
        var json = JsonSerializer.Serialize(envelope, BroadcastPayloadBuilder.JsonOptions);

        var scope = isolation.Current;
        foreach (var channel in channels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await redis.PublishAsync(prefix + IsolationKey.Scope(channel, scope), json).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketId);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BroadcastAuthResult.Allowed(string.Empty, BroadcastSigning.SerializeChannelData(channelData)));
    }
}

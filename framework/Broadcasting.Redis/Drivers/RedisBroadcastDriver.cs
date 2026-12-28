using Larasharp.Framework.Foundation.Isolation;
using System.Buffers;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Publishes broadcast events to Redis pub/sub channels.</summary>
public sealed class RedisBroadcastDriver : IBroadcastDriver
{
    private readonly Lazy<IRedisConnection> redis;
    private readonly string prefix;
    private readonly IIsolationScope isolation;
    private readonly Secret? encryptionMasterKey;

    public RedisBroadcastDriver(
        IRedisConnection redis, string prefix = "", IIsolationScope? isolationScope = null, Secret? encryptionMasterKey = null)
    {
        ArgumentNullException.ThrowIfNull(redis);
        ArgumentNullException.ThrowIfNull(prefix);
        this.redis = new Lazy<IRedisConnection>(redis);
        this.prefix = prefix;
        isolation = isolationScope ?? NullIsolationScope.Instance;
        this.encryptionMasterKey = encryptionMasterKey;
    }

    internal RedisBroadcastDriver(Func<IRedisConnection> resolve, string prefix, IIsolationScope? isolationScope, Secret? encryptionMasterKey)
    {
        redis = new Lazy<IRedisConnection>(resolve, LazyThreadSafetyMode.PublicationOnly);
        this.prefix = prefix;
        isolation = isolationScope ?? NullIsolationScope.Instance;
        this.encryptionMasterKey = encryptionMasterKey;
    }

    /// <inheritdoc />
    public string Name => "redis";

    /// <inheritdoc />
    public async Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var scope = isolation.Current;
        foreach (var delivery in message.Deliveries)
        {
            var json = WriteEnvelope(message, delivery.DataJson);
            foreach (var channel in delivery.Channels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await redis.Value.PublishAsync(prefix + IsolationKey.Scope(channel, scope), json).ConfigureAwait(false);
            }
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
        var sharedSecret = Channel.IsEncryptedPrivate(channelName)
            ? Convert.ToBase64String(BroadcastSigning.DeriveSharedSecret(encryptionMasterKey, channelName, isolation.Current))
            : null;
        return Task.FromResult(BroadcastAuthResult.Allowed(string.Empty, BroadcastSigning.SerializeChannelData(channelData), sharedSecret));
    }

    /// <summary>Writes the data as a JSON object, because pusher-js and Laravel Echo read it in this form too.</summary>
    private static string WriteEnvelope(BroadcastMessage message, string dataJson)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("event", message.EventName);
            writer.WritePropertyName("data");
            writer.WriteRawValue(dataJson);
            writer.WriteString("socket", message.SocketId);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}

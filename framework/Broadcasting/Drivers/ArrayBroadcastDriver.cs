using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Records broadcasts in memory for local development and automated testing.</summary>
/// <remarks>
/// It records the plain payload of an encrypted channel only as the driver of the connection.
/// When another driver passes the event on, it records the encrypted deliveries instead.
/// </remarks>
public sealed class ArrayBroadcastDriver : ILocalBroadcastDriver, ISingleServerOnly
{
    private readonly Lock gate = new();
    private readonly List<BroadcastRecord> sent = [];

    /// <inheritdoc />
    public string Name => "array";

    public string SingleServerReason => "ArrayBroadcastDriver records broadcast events only in process memory.";
    public string SingleServerFix => "Set BROADCAST_CONNECTION to a driver that reaches the clients of every server, or to log or null.";

    /// <summary>Gets a snapshot of all recorded broadcasts in order.</summary>
    public IReadOnlyList<BroadcastRecord> Sent
    {
        get
        {
            lock (gate)
                return [.. sent];
        }
    }

    /// <inheritdoc />
    public Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();

        var plainPayload = message.PlainPayloadFor(this);
        var record = new BroadcastRecord(
            message.Channels,
            message.EventName,
            plainPayload is null ? null : new Dictionary<string, object?>(plainPayload, StringComparer.Ordinal),
            message.SocketId,
            Name,
            message.EventType)
        {
            Deliveries = plainPayload is null ? message.Deliveries : [],
            EventTypeName = message.EventTypeName,
            IsolationScope = IsolationFlow.Current,
        };
        lock (gate)
            sent.Add(record);
        return Task.CompletedTask;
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
        var auth = $"array:{socketId}:{channelName}";
        return Task.FromResult(BroadcastAuthResult.Allowed(auth, BroadcastSigning.SerializeChannelData(channelData)));
    }

    /// <summary>Clears all recorded broadcasts.</summary>
    public void Clear()
    {
        lock (gate)
            sent.Clear();
    }
}

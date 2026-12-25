using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Records broadcasts in memory for local development and automated testing.</summary>
public sealed class ArrayBroadcastDriver(IBroadcastEncrypter? encrypter = null) : IBroadcastDriver, ISingleServerOnly
{
    private readonly Lock gate = new();
    private readonly List<BroadcastRecord> sent = [];

    /// <inheritdoc />
    public string Name => "array";

    public string SingleServerReason => "ArrayBroadcastDriver records broadcast events only in process memory.";
    public string SingleServerFix => "Set BROADCAST_CONNECTION=redis, pusher, reverb, websocket (with REDIS_CONNECTION), log, or null.";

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
    public Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        CancellationToken cancellationToken = default) =>
        BroadcastAsync(channels, eventName, payload, socketId, eventType: null, eventTypeName: null, cancellationToken);

    internal Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId,
        Type? eventType,
        string? eventTypeName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channels);
        BroadcastPayloadBuilder.ValidateEventName(eventName);
        ArgumentNullException.ThrowIfNull(payload);
        BroadcastDelivery.RequireEncrypter(channels, encrypter);
        cancellationToken.ThrowIfCancellationRequested();

        var record = new BroadcastRecord(
            [.. channels],
            eventName,
            new Dictionary<string, object?>(payload, StringComparer.Ordinal),
            socketId,
            Name,
            eventType)
        {
            EventTypeName = eventTypeName ?? eventType?.FullName,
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

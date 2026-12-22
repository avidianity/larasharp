using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Queued job that delivers a serialized broadcast payload through <see cref="IBroadcaster"/>.</summary>
public sealed class BroadcastEventJob : Job
{
    /// <summary>Gets the target channel names.</summary>
    public required IReadOnlyList<string> Channels { get; init; }

    /// <summary>Gets the broadcast event name.</summary>
    public required string EventName { get; init; }

    /// <summary>Gets the JSON-encoded event payload object.</summary>
    public required string PayloadJson { get; init; }

    /// <summary>Gets the optional sender socket ID to exclude.</summary>
    public string? SocketId { get; init; }

    /// <summary>Gets the optional broadcast driver connection name.</summary>
    public string? BroadcastConnection { get; init; }

    /// <summary>Gets the optional CLR full name of the originating broadcast event type.</summary>
    public string? EventTypeName { get; init; }

    /// <inheritdoc />
    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var broadcaster = context.Services?.GetService<IBroadcaster>()
            ?? throw new InvalidOperationException("Broadcasting a queued event requires IBroadcaster to be registered.");
        var payload = BroadcastPayloadBuilder.DeserializePayload(PayloadJson);
        return broadcaster.BroadcastAsync(Channels, EventName, payload, SocketId, BroadcastConnection, EventTypeName, cancellationToken);
    }

    internal static BroadcastEventJob Create(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId,
        string? connection,
        string? eventTypeName = null) => new()
    {
        Channels = [.. channels],
        EventName = eventName,
        PayloadJson = BroadcastPayloadBuilder.SerializePayload(payload),
        SocketId = socketId,
        BroadcastConnection = connection,
        EventTypeName = eventTypeName,
    };
}

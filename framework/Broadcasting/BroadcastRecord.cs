namespace Larasharp.Framework.Broadcasting;

/// <summary>A broadcast that the array driver or a test fake recorded.</summary>
/// <param name="Channels">The channels of the event, encrypted ones included.</param>
/// <param name="EventName">The event name that clients listen to.</param>
/// <param name="PlainPayload">The payload for assertions. It is never encrypted, and null when the recorder did not receive it.</param>
/// <param name="SocketId">The socket that must not receive the event, or null.</param>
/// <param name="Connection">The name of the driver that recorded the event.</param>
/// <param name="EventType">The event type, or null for an event without a type.</param>
public sealed record BroadcastRecord(
    IReadOnlyList<string> Channels,
    string EventName,
    IReadOnlyDictionary<string, object?>? PlainPayload,
    string? SocketId,
    string Connection,
    Type? EventType = null)
{
    private readonly IReadOnlyDictionary<string, object?>? plainPayload = PlainPayload;

    /// <summary>Gets the payload for assertions. It is never encrypted, not even on encrypted channels.</summary>
    /// <exception cref="InvalidOperationException">Another driver passed an event with an encrypted channel to the recorder.</exception>
    public IReadOnlyDictionary<string, object?> PlainPayload
    {
        get => plainPayload ?? throw new InvalidOperationException(
            $"The plain payload of '{EventName}' was not recorded, because another driver passed on this event with an encrypted channel. "
            + "Read Deliveries, or make the recording driver the connection of the event.");
        init => plainPayload = value;
    }

    /// <summary>Gets the encrypted deliveries when <see cref="PlainPayload"/> was not recorded, and an empty list otherwise.</summary>
    public IReadOnlyList<BroadcastDelivery> Deliveries { get; init; } = [];

    /// <summary>Gets the optional CLR full name of the originating broadcast event type.</summary>
    public string? EventTypeName { get; init; }

    /// <summary>Gets the isolation scope of the broadcast, or null without one.</summary>
    public string? IsolationScope { get; init; }

    /// <summary>Returns the event name and the channels, without the payload.</summary>
    public override string ToString() => $"{EventName} on {string.Join(", ", Channels)}";
}

namespace Larasharp.Framework.Broadcasting;

/// <summary>Immutable record of a broadcast captured by in-memory drivers and test fakes.</summary>
public sealed record BroadcastRecord(
    IReadOnlyList<string> Channels,
    string EventName,
    IReadOnlyDictionary<string, object?> Payload,
    string? SocketId,
    string Connection,
    Type? EventType = null)
{
    /// <summary>Gets the optional CLR full name of the originating broadcast event type.</summary>
    public string? EventTypeName { get; init; }

    /// <summary>Gets the isolation scope of the broadcast, or null without one.</summary>
    public string? IsolationScope { get; init; }
}

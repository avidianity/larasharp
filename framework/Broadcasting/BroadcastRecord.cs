namespace Larasharp.Framework.Broadcasting;

/// <summary>Immutable record of a broadcast captured by in-memory drivers and test fakes.</summary>
public sealed record BroadcastRecord(
    IReadOnlyList<string> Channels,
    string EventName,
    IReadOnlyDictionary<string, object?> Payload,
    string? SocketId,
    string Connection,
    Type? EventType = null,
    string? EventTypeName = null);

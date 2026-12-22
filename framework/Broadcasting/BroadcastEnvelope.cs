namespace Larasharp.Framework.Broadcasting;

internal sealed record BroadcastEnvelope(
    string[] Channels,
    string EventName,
    IReadOnlyDictionary<string, object?> Payload,
    string? SocketId,
    string? Connection);

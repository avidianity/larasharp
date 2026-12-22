namespace Larasharp.Framework.Broadcasting;

/// <summary>Envelope exchanged over <see cref="Contracts.IBroadcastBackplane"/> between server nodes.</summary>
public sealed record BroadcastBackplaneMessage(
    string OriginNodeId,
    IReadOnlyList<string> Channels,
    string EventName,
    string DataJson,
    string? SocketId);

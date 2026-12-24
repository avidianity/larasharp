using System.Text.Json.Serialization;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Envelope exchanged over <see cref="Contracts.IBroadcastBackplane"/> between server nodes.</summary>
public sealed record BroadcastBackplaneMessage(
    string OriginNodeId,
    IReadOnlyList<string> Channels,
    string EventName,
    string DataJson,
    string? SocketId)
{
    /// <summary>Gets the authenticated presence user identifier for client whisper frames, when applicable.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UserId { get; init; }
}

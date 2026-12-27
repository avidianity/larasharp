using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Built-in Pusher-protocol WebSocket server settings.</summary>
public sealed record WebSocketBroadcastOptions
{
    internal const string DefaultKey = "larasharp-key";
    internal const string DefaultSecret = "larasharp-secret";

    public string Path { get; init; } = "/app/{key}";
    public string AppId { get; init; } = "larasharp";
    public string Key { get; init; } = DefaultKey;
    public Secret Secret { get; init; } = new(DefaultSecret);
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan ActivityTimeout { get; init; } = TimeSpan.FromSeconds(120);
    public int MaxMessageBytes { get; init; } = 65_536;
    public int MaxChannelsPerConnection { get; init; } = 100;
    public int MaxPresenceMembers { get; init; } = 1000;
}

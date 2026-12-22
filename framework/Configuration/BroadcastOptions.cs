namespace Larasharp.Framework.Configuration;

/// <summary>Broadcasting driver and server settings.</summary>
public sealed record BroadcastOptions(string Default)
{
    public PusherBroadcastOptions? Pusher { get; init; }
    public RedisBroadcastOptions? Redis { get; init; }
    public WebSocketBroadcastOptions WebSocket { get; init; } = new();
}

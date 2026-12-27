using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Pusher and Reverb HTTP API and channel signing settings.</summary>
public sealed record PusherBroadcastOptions(
    string AppId,
    string Key,
    Secret Secret,
    string Cluster = "mt1",
    string? Host = null,
    int Port = 443,
    string Scheme = "https");

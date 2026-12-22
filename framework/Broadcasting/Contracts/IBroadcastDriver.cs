namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Delivers broadcast payloads and signs channel authorizations for a single backend.</summary>
public interface IBroadcastDriver
{
    /// <summary>Gets the driver name.</summary>
    string Name { get; }

    /// <summary>Broadcasts an event payload to one or more channel names.</summary>
    Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Produces a channel authorization response for an already-authorized subscription.</summary>
    Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData = null,
        CancellationToken cancellationToken = default);
}

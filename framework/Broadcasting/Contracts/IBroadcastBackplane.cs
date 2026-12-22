namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Pub/sub backplane for fanning out built-in WebSocket hub broadcasts across multiple server nodes.</summary>
public interface IBroadcastBackplane
{
    /// <summary>Publishes a hub broadcast envelope to peer nodes.</summary>
    Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default);

    /// <summary>Subscribes to hub broadcast envelopes from peer nodes.</summary>
    Task<IAsyncDisposable> SubscribeAsync(
        Func<BroadcastBackplaneMessage, Task> handler,
        CancellationToken cancellationToken = default);
}

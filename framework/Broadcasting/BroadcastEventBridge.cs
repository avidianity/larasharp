using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Bridges <see cref="IShouldBroadcast"/> events dispatched through <c>EventDispatcher</c> to immediate or queued broadcasting.</summary>
public sealed class BroadcastEventBridge : IEventDispatchInterceptor
{
    private readonly IBroadcaster broadcaster;
    private readonly QueueManager queue;
    private readonly IBroadcastEncrypter? encrypter;

    public BroadcastEventBridge(IBroadcaster broadcaster, QueueManager queue, IBroadcastEncrypter? encrypter = null)
    {
        ArgumentNullException.ThrowIfNull(broadcaster);
        ArgumentNullException.ThrowIfNull(queue);
        this.broadcaster = broadcaster;
        this.queue = queue;
        this.encrypter = encrypter;
    }

    /// <inheritdoc />
    public Task OnDispatchedAsync(object value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is not IShouldBroadcast broadcastEvent)
            return Task.CompletedTask;
        if (!BroadcastPayloadBuilder.TryBuildEnvelope(broadcastEvent, broadcaster.GetCurrentSocketId, null, out var envelope))
            return Task.CompletedTask;

        BroadcastMessage.RequireEncrypter(envelope.Channels, encrypter);
        var queueName = broadcastEvent.BroadcastQueue();
        var concrete = broadcastEvent.GetType();
        var immediate = concrete.IsDefined(typeof(BroadcastNowAttribute), inherit: true);
        var afterCommit = concrete.IsDefined(typeof(AfterCommitAttribute), inherit: true);

        if (afterCommit && AmbientTransaction.Current is { } transaction)
        {
            transaction.AfterCommit(queue.ScheduledJobs.KeepIsolation(token =>
                DeliverAsync(broadcastEvent, envelope, queueName, immediate, concrete.FullName, token)));
            return Task.CompletedTask;
        }

        return DeliverAsync(broadcastEvent, envelope, queueName, immediate, concrete.FullName, cancellationToken);
    }

    private Task DeliverAsync(
        IShouldBroadcast broadcastEvent,
        BroadcastEnvelope envelope,
        string? queueName,
        bool immediate,
        string? eventTypeName,
        CancellationToken cancellationToken)
    {
        if (immediate)
            return broadcaster.BroadcastEventAsync(broadcastEvent, envelope.SocketId, cancellationToken);

        var job = BroadcastEventJob.Create(envelope.Channels, envelope.EventName, envelope.Payload, envelope.SocketId, envelope.Connection, eventTypeName);
        return queueName is null
            ? queue.DispatchAsync(job, cancellationToken)
            : queue.DispatchAsync(job, new DispatchOptions { Queue = queueName }, cancellationToken);
    }
}

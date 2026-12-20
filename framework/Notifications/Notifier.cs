using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications;

/// <summary>The <c>Notify</c> service: queues one job per channel.</summary>
/// <param name="queue">The queue.</param>
/// <param name="options">Where to queue notification jobs.</param>
public sealed class Notifier(QueueManager queue, DispatchOptions options)
{
    /// <summary>Queues a notification for each channel the notification picks.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <param name="notification">The notification.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when every channel is queued.</returns>
    public Task SendAsync(Recipient recipient, Notification notification, CancellationToken cancellationToken) =>
        SendAsync(recipient, notification, options, cancellationToken);

    /// <summary>Queues a notification for each channel using the supplied base dispatch options.</summary>
    /// <param name="recipient">The recipient.</param>
    /// <param name="notification">The notification.</param>
    /// <param name="defaults">Base dispatch options before per-channel overrides.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when every channel is queued.</returns>
    public async Task SendAsync(Recipient recipient, Notification notification, DispatchOptions defaults, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(defaults);
        var notificationName = JobRegistry.NameOf(notification.GetType());
        _ = queue.Runtime.Registry.Resolve(notificationName);
        var dispatches = notification.Via(recipient)
            .Select(channel =>
            {
                var dispatch = notification.DispatchFor(recipient, channel, defaults) ?? defaults;
                _ = queue.Connection(dispatch.Connection);
                return (Channel: channel, Options: dispatch);
            })
            .ToArray();
        foreach (var (channel, dispatch) in dispatches)
        {
            var job = new SendNotificationJob
            {
                Channel = channel,
                Recipient = recipient,
                Notification = notificationName,
                Data = JobRegistry.Serialize(notification),
                Instance = notification,
            };
            await queue.DispatchAsync(job, dispatch, cancellationToken).ConfigureAwait(false);
        }
    }
}

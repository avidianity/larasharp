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
    public async Task SendAsync(Recipient recipient, Notification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(notification);
        var registry = queue.Runtime.Registry;
        foreach (var channel in notification.Via(recipient))
        {
            var job = new SendNotificationJob
            {
                Channel = channel,
                Recipient = recipient,
                Notification = JobRegistry.NameOf(notification.GetType()),
                Data = JobRegistry.Serialize(notification),
            };
            await queue.DispatchAsync(job, options, cancellationToken).ConfigureAwait(false);
        }
    }
}

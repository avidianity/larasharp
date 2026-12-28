using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Notifications;

/// <summary>The <c>Notify</c> service: queues one job per channel or delivers inline.</summary>
/// <param name="queue">The queue.</param>
/// <param name="options">Where to queue notification jobs.</param>
public sealed class Notifier(QueueManager queue, DispatchOptions options) : INotifier
{
    /// <inheritdoc />
    public Task SendAsync(Recipient recipient, Notification notification, CancellationToken cancellationToken) =>
        SendAsync(recipient, notification, options, cancellationToken);

    /// <inheritdoc />
    public Task SendAsync(Recipient recipient, Notification notification, DispatchOptions defaults, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        return SendAsync([recipient], notification, defaults, cancellationToken);
    }

    /// <inheritdoc />
    public Task SendAsync(IEnumerable<Recipient> recipients, Notification notification, CancellationToken cancellationToken) =>
        SendAsync(recipients, notification, options, cancellationToken);

    /// <inheritdoc />
    public async Task SendAsync(IEnumerable<Recipient> recipients, Notification notification, DispatchOptions defaults, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(defaults);
        cancellationToken.ThrowIfCancellationRequested();
        var notificationName = JobRegistry.NameOf(notification.GetType());
        _ = queue.Jobs.Registry.Resolve(notificationName);

        var dispatches = PlanDispatches(recipients, notification, defaults);
        var data = JobRegistry.Serialize(notification);
        foreach (var (recipient, channel, dispatch) in dispatches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var job = new SendNotificationJob
            {
                Channel = channel,
                Recipient = recipient,
                Notification = notificationName,
                Data = data,
                NotificationId = Ulid.New(),
                Instance = notification,
            };
            await queue.Jobs.DispatchAsync(job, dispatch, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task SendNowAsync(Recipient recipient, Notification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        return SendNowAsync([recipient], notification, cancellationToken);
    }

    /// <inheritdoc />
    public async Task SendNowAsync(IEnumerable<Recipient> recipients, Notification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(notification);
        cancellationToken.ThrowIfCancellationRequested();

        var targets = new List<(Recipient Recipient, string[] Channels)>();
        foreach (var recipient in recipients)
            targets.Add((recipient, NotificationDeliveryPipeline.ValidateAndResolveChannels(recipient, notification)));

        foreach (var (recipient, channels) in targets)
        {
            foreach (var channel in channels)
            {
                await NotificationDeliveryPipeline.DeliverAsync(
                    queue.Jobs, queue.Jobs.Services, recipient, notification, channel, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private List<(Recipient Recipient, string Channel, DispatchOptions Options)> PlanDispatches(
        IEnumerable<Recipient> recipients, Notification notification, DispatchOptions defaults)
    {
        var dispatches = new List<(Recipient Recipient, string Channel, DispatchOptions Options)>();
        foreach (var recipient in recipients)
        {
            foreach (var channel in NotificationDeliveryPipeline.ValidateAndResolveChannels(recipient, notification))
            {
                var dispatch = notification.DispatchFor(recipient, channel, defaults) ?? defaults;
                _ = queue.Connection(dispatch.Connection);
                dispatches.Add((recipient, channel, dispatch));
            }
        }
        return dispatches;
    }
}

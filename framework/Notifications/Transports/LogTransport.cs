using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications.Transports;

/// <summary>Routes email through the configured mailer, persists database notifications when configured, and logs others.</summary>
/// <param name="logger">The log.</param>
public sealed class LogTransport(
    ILogger logger,
    IMailTransport? mail = null,
    INotificationStore? store = null,
    TimeProvider? time = null) : INotificationTransport
{
    /// <inheritdoc />
    public async Task SendAsync(Delivery delivery, CancellationToken cancellationToken) =>
        _ = await TrySendAsync(delivery, cancellationToken).ConfigureAwait(false);

    internal Task<bool> TrySendAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        cancellationToken.ThrowIfCancellationRequested();
        if (mail is not null && delivery.Channel == Notification.Mail)
            return NotificationTransports.SendMailAsync(mail, delivery, cancellationToken);
        if (store is not null && delivery.Channel == Notification.Database)
            return NotificationTransports.SaveDatabaseAsync(store, delivery, time, cancellationToken);
        JobsLog.Notification(logger, delivery.Notification, delivery.Channel);
        return Task.FromResult(true);
    }
}

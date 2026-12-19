using Larasharp.Framework.Mail;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications;

/// <summary>The <c>log</c> driver and default: writes each message to the log and sends nothing.</summary>
/// <param name="logger">The log.</param>
public sealed class LogTransport(ILogger logger, IMailTransport? mail = null) : INotificationTransport
{
    /// <inheritdoc />
    public Task SendAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (mail is not null && delivery.Channel == Notification.Mail)
            return NotificationTransports.SendMailAsync(mail, delivery, cancellationToken);
        JobsLog.Notification(logger, delivery.Notification, delivery.Channel, delivery.Route, delivery.Subject, delivery.Body);
        return Task.CompletedTask;
    }
}

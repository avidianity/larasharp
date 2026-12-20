using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications.Channels;

/// <summary>Built-in renderers shared by the service provider and standalone queues.</summary>
internal sealed class NotificationChannel(
    string name,
    Func<Recipient, string?> address,
    Func<Notification, Recipient, NotificationFormat, (string Subject, string Body)> render) : INotificationChannel
{
    internal static NotificationChannel Mail { get; } = new(Notification.Mail, recipient => recipient.Email,
        (notification, recipient, format) =>
        {
            var message = notification.ToMail(recipient, format);
            return (message.Subject, message.Body);
        });

    internal static NotificationChannel Text { get; } = new(Notification.Text, recipient => recipient.Phone,
        (notification, recipient, format) => ("", notification.ToText(recipient, format).Body));

    public Delivery Render(Notification notification, Recipient recipient, NotificationFormat format)
    {
        var route = address(recipient);
        if (string.IsNullOrWhiteSpace(route))
            throw new InvalidOperationException($"Recipient {recipient.Id} has no {name} address.");
        var (subject, body) = render(notification, recipient, format);
        return new Delivery(JobRegistry.NameOf(notification.GetType()), name, recipient, route, subject, body);
    }
}

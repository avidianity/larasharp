using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications.Channels;

/// <summary>Built-in renderers shared by the service provider and standalone queues.</summary>
internal sealed class NotificationChannel(
    string name,
    Func<Recipient, string?> address,
    Func<Notification, Recipient, NotificationFormat, string, (string Subject, string Body, Email? Email)> render) : INotificationChannel
{
    internal static NotificationChannel Mail { get; } = new(Notification.Mail, recipient => recipient.RouteFor(Notification.Mail),
        (notification, recipient, format, route) =>
        {
            var message = notification.ToMail(recipient, format);
            return (message.Subject, message.Body, message.HasExtendedFields ? message.ToEmail(route) : null);
        });

    internal static NotificationChannel Text { get; } = new(Notification.Text, recipient => recipient.RouteFor(Notification.Text),
        (notification, recipient, format, _) => ("", notification.ToText(recipient, format).Body, null));

    internal static NotificationChannel Database { get; } = new(Notification.Database, recipient => recipient.RouteFor(Notification.Database),
        (notification, recipient, format, _) =>
        {
            var message = notification.ToDatabase(recipient, format);
            var type = string.IsNullOrWhiteSpace(message.Type) ? JobRegistry.NameOf(notification.GetType()) : message.Type;
            return (type, message.Data, null);
        });

    public Delivery Render(Notification notification, Recipient recipient, NotificationFormat format)
    {
        var route = address(recipient);
        if (string.IsNullOrWhiteSpace(route))
            throw new InvalidOperationException($"Recipient {recipient.Id} has no {name} address.");
        var (subject, body, email) = render(notification, recipient, format, route);
        return new Delivery(JobRegistry.NameOf(notification.GetType()), name, recipient, route, subject, body)
        {
            Email = email,
        };
    }
}

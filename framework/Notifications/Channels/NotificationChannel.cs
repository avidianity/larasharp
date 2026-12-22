using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications.Channels;

/// <summary>Built-in renderers shared by the service provider and standalone queues.</summary>
internal sealed class NotificationChannel(
    string name,
    Func<Recipient, string?> address,
    Func<Notification, Recipient, NotificationFormat, string, (string Subject, string Body, Email? Email)> render,
    bool skipsMissingRoute = true) : INotificationChannel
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
        },
        skipsMissingRoute: false);

    public Delivery Render(Notification notification, Recipient recipient, NotificationFormat format) =>
        TryRender(notification, recipient, format) ?? throw MissingRoute(recipient);

    /// <summary>
    /// Renders the delivery, or returns <see langword="null"/> when the recipient has no route for a channel that
    /// skips missing routes. Mail and text skip such recipients; the database channel still fails because an
    /// anonymous recipient cannot own stored notifications.
    /// </summary>
    internal Delivery? TryRender(Notification notification, Recipient recipient, NotificationFormat format)
    {
        var route = address(recipient);
        if (string.IsNullOrWhiteSpace(route))
            return skipsMissingRoute ? null : throw MissingRoute(recipient);
        var (subject, body, email) = render(notification, recipient, format, route);
        return new Delivery(JobRegistry.NameOf(notification.GetType()), name, recipient, route, subject, body)
        {
            Email = email,
        };
    }

    private InvalidOperationException MissingRoute(Recipient recipient) =>
        new($"Recipient {recipient.Id} has no {name} address.");
}

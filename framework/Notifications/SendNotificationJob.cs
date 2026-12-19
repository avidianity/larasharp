using Larasharp.Platform.Queue;

namespace Larasharp.Platform.Notifications;

/// <summary>Renders a notification for one channel and hands it to the configured transport.</summary>
public sealed class SendNotificationJob : Job
{
    /// <summary>Gets the channel.</summary>
    public required string Channel { get; init; }

    /// <summary>Gets the recipient.</summary>
    public required Recipient Recipient { get; init; }

    /// <summary>Gets the notification's registered name.</summary>
    public required string Notification { get; init; }

    /// <summary>Gets the notification as JSON.</summary>
    public required string Data { get; init; }

    /// <inheritdoc />
    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var notification = (Notification)context.Runtime.Registry.Deserialize(Notification, Data);
        var format = new NotificationFormat(TimeZoneInfo.FindSystemTimeZoneById(Recipient.TimeZone));
        var transport = (INotificationTransport)context.Runtime.Create(typeof(INotificationTransport));
        return transport.SendAsync(Render(notification, format), cancellationToken);
    }

    private Delivery Render(Notification notification, NotificationFormat format) => Channel switch
    {
        Notifications.Notification.Mail => Mail(notification.ToMail(Recipient, format)),
        Notifications.Notification.Text => new Delivery(Notification, Channel, Recipient, Route(Recipient.Phone), "",
            notification.ToText(Recipient, format).Body),
        _ => throw new NotSupportedException($"Unknown notification channel {Channel}."),
    };

    private Delivery Mail(MailMessage message) =>
        new(Notification, Channel, Recipient, Route(Recipient.Email), message.Subject, message.Body);

    private string Route(string? address) =>
        address ?? throw new InvalidOperationException($"Recipient {Recipient.Id} has no {Channel} address.");
}

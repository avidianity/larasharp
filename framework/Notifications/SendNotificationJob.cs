using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications;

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
        var channel = ResolveChannel(context.Runtime.Services);
        return transport.SendAsync(channel.Render(notification, Recipient, format), cancellationToken);
    }

    private INotificationChannel ResolveChannel(IServiceProvider? services)
    {
        if (services is IKeyedServiceProvider && services.GetKeyedService<INotificationChannel>(Channel) is { } channel)
            return channel;

        // Standalone queues may supply only an INotificationTransport.
        return Channel switch
        {
            Notifications.Notification.Mail => NotificationChannel.Mail,
            Notifications.Notification.Text => NotificationChannel.Text,
            _ => throw new NotSupportedException($"Unknown notification channel {Channel}."),
        };
    }
}

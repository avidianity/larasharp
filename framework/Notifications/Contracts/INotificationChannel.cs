namespace Larasharp.Framework.Notifications.Contracts;

/// <summary>Renders a notification for one destination in the recipient's time zone.</summary>
public interface INotificationChannel
{
    Delivery Render(Notification notification, Recipient recipient, NotificationFormat format);
}

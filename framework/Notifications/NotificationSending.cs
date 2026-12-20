using Larasharp.Framework.Events;

namespace Larasharp.Framework.Notifications;

/// <summary>Call Cancel from an inline listener to prevent notification delivery.</summary>
[InlineEvent]
public sealed class NotificationSending(Recipient recipient, Notification notification, string channel)
{
    /// <summary>Gets the recipient.</summary>
    public Recipient Recipient { get; } = recipient;

    /// <summary>Gets the notification.</summary>
    public Notification Notification { get; } = notification;

    /// <summary>Gets the channel name.</summary>
    public string Channel { get; } = channel;

    /// <summary>Gets a value indicating whether delivery was cancelled.</summary>
    public bool Cancelled { get; private set; }

    /// <summary>Cancels notification delivery.</summary>
    public void Cancel() => Cancelled = true;
}

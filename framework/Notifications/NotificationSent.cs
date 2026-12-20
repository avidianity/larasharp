using Larasharp.Framework.Events;

namespace Larasharp.Framework.Notifications;

/// <summary>Raised after the transport delivers the notification.</summary>
[InlineEvent]
public sealed record NotificationSent(Recipient Recipient, Notification Notification, string Channel, Delivery Delivery);

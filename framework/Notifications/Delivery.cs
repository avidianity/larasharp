namespace Larasharp.Framework.Notifications;

/// <summary>A rendered notification on its way to one channel.</summary>
/// <param name="Notification">The notification's registered name.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Recipient">The recipient.</param>
/// <param name="Route">The address on that channel.</param>
/// <param name="Subject">The subject, empty for text messages.</param>
/// <param name="Body">The body.</param>
public sealed record Delivery(string Notification, string Channel, Recipient Recipient, string Route, string Subject, string Body);

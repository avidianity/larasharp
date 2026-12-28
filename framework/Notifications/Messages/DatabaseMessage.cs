namespace Larasharp.Framework.Notifications.Messages;

/// <summary>A rendered notification payload for the <see cref="Notification.Database"/> channel.</summary>
/// <param name="Data">The JSON payload.</param>
/// <param name="Type">An optional logical notification type overriding the notification's registered name.</param>
public sealed record DatabaseMessage(string Data, string? Type = null);

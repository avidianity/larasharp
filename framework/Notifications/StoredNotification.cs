namespace Larasharp.Framework.Notifications;

/// <summary>A notification persisted by an <see cref="Contracts.INotificationStore"/>.</summary>
public sealed record StoredNotification(
    Guid Id,
    string RecipientId,
    string Type,
    string Data,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt = null);

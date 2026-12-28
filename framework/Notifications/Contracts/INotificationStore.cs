using Larasharp.Framework.Support;

namespace Larasharp.Framework.Notifications.Contracts;

/// <summary>Persists notifications delivered through the <see cref="Notification.Database"/> channel.</summary>
public interface INotificationStore
{
    /// <summary>Saves a stored notification record.</summary>
    Task SaveAsync(StoredNotification notification, CancellationToken cancellationToken);

    /// <summary>Lists notifications for a recipient, newest first.</summary>
    Task<IReadOnlyList<StoredNotification>> ListAsync(
        string recipientType, string recipientId, bool unreadOnly, CancellationToken cancellationToken);

    /// <summary>Marks one notification as read for a recipient.</summary>
    Task<bool> MarkAsReadAsync(
        Ulid id, string recipientType, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken);

    /// <summary>Marks one notification as unread for a recipient.</summary>
    Task<bool> MarkAsUnreadAsync(
        Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken);

    /// <summary>Marks all unread notifications as read for a recipient and returns the count updated.</summary>
    Task<int> MarkAllAsReadAsync(
        string recipientType, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken);

    /// <summary>Deletes one stored notification belonging to a recipient.</summary>
    Task<bool> DeleteAsync(
        Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken);
}

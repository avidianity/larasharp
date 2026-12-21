namespace Larasharp.Framework.Notifications.Contracts;

/// <summary>Persists notifications delivered through the <see cref="Notification.Database"/> channel.</summary>
public interface INotificationStore
{
    /// <summary>Saves a stored notification record.</summary>
    Task SaveAsync(StoredNotification notification, CancellationToken cancellationToken);

    /// <summary>Lists notifications for <paramref name="recipientId"/>, newest first.</summary>
    Task<IReadOnlyList<StoredNotification>> ListAsync(string recipientId, bool unreadOnly, CancellationToken cancellationToken);

    /// <summary>Marks one notification as read for <paramref name="recipientId"/>.</summary>
    Task<bool> MarkAsReadAsync(Guid id, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken);

    /// <summary>Marks one notification as unread for <paramref name="recipientId"/>.</summary>
    Task<bool> MarkAsUnreadAsync(Guid id, string recipientId, CancellationToken cancellationToken);

    /// <summary>Marks all unread notifications as read for <paramref name="recipientId"/> and returns the count updated.</summary>
    Task<int> MarkAllAsReadAsync(string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken);

    /// <summary>Deletes one stored notification belonging to <paramref name="recipientId"/>.</summary>
    Task<bool> DeleteAsync(Guid id, string recipientId, CancellationToken cancellationToken);
}

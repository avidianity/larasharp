using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications.Contracts;

namespace Larasharp.Framework.Notifications;

/// <summary>Thread-safe in-memory store for database channel notifications. Each isolation scope has its own notifications.</summary>
/// <param name="isolation">The isolation scope, or null when the application has none.</param>
public sealed class MemoryNotificationStore(IIsolationScope? isolation = null) : INotificationStore, ISingleServerOnly
{
    private readonly Lock gate = new();
    private readonly List<(string? Scope, StoredNotification Notification)> items = [];

    public string SingleServerReason => "MemoryNotificationStore keeps database notifications only in process memory.";
    public string SingleServerFix => "Install Larasharp.Notifications.Database or register a shared INotificationStore.";

    /// <inheritdoc />
    public Task SaveAsync(StoredNotification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        cancellationToken.ThrowIfCancellationRequested();
        var scope = isolation?.Current;
        lock (gate)
        {
            if (items.Any(item => item.Scope == scope && item.Notification.Id == notification.Id))
                return Task.CompletedTask;
            items.Add((scope, notification));
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredNotification>> ListAsync(string recipientId, bool unreadOnly, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            IReadOnlyList<StoredNotification> matches =
            [
                .. items
                    .Where(item => IsOf(recipientId, item) && (!unreadOnly || item.Notification.ReadAt is null))
                    .Select(static item => item.Notification)
                    .OrderByDescending(static item => item.CreatedAt)
                    .ThenByDescending(static item => item.Id.ToString("D"), StringComparer.Ordinal),
            ];
            return Task.FromResult(matches);
        }
    }

    /// <inheritdoc />
    public Task<bool> MarkAsReadAsync(Guid id, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken) =>
        UpdateReadStateAsync(id, recipientId, readAt, cancellationToken);

    /// <inheritdoc />
    public Task<bool> MarkAsUnreadAsync(Guid id, string recipientId, CancellationToken cancellationToken) =>
        UpdateReadStateAsync(id, recipientId, null, cancellationToken);

    /// <inheritdoc />
    public Task<int> MarkAllAsReadAsync(string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var updated = 0;
            for (var index = 0; index < items.Count; index++)
            {
                var (scope, notification) = items[index];
                if (!IsOf(recipientId, items[index]) || notification.ReadAt is not null)
                    continue;
                items[index] = (scope, notification with { ReadAt = readAt });
                updated++;
            }
            return Task.FromResult(updated);
        }
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid id, string recipientId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var index = items.FindIndex(item => item.Notification.Id == id && IsOf(recipientId, item));
            if (index < 0)
                return Task.FromResult(false);
            items.RemoveAt(index);
            return Task.FromResult(true);
        }
    }

    private Task<bool> UpdateReadStateAsync(Guid id, string recipientId, DateTimeOffset? readAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var index = items.FindIndex(item => item.Notification.Id == id && IsOf(recipientId, item));
            if (index < 0)
                return Task.FromResult(false);
            var (scope, notification) = items[index];
            if (notification.ReadAt is null == readAt is null)
                return Task.FromResult(false);
            items[index] = (scope, notification with { ReadAt = readAt });
            return Task.FromResult(true);
        }
    }

    private bool IsOf(string recipientId, (string? Scope, StoredNotification Notification) item) =>
        item.Notification.RecipientId == recipientId && item.Scope == isolation?.Current;
}

using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications.Contracts;

namespace Larasharp.Framework.Notifications;

/// <summary>Thread-safe in-memory store for database channel notifications.</summary>
public sealed class MemoryNotificationStore : INotificationStore, ISingleServerOnly
{
    private readonly Lock gate = new();
    private readonly List<StoredNotification> items = [];

    public string SingleServerReason => "MemoryNotificationStore keeps database notifications only in process memory.";
    public string SingleServerFix => "Register a database-backed or shared INotificationStore.";

    /// <inheritdoc />
    public Task SaveAsync(StoredNotification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            items.Add(notification);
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
                    .Where(item => item.RecipientId == recipientId && (!unreadOnly || item.ReadAt is null))
                    .Reverse(),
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
                if (items[index].RecipientId != recipientId || items[index].ReadAt is not null)
                    continue;
                items[index] = items[index] with { ReadAt = readAt };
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
            var index = items.FindIndex(item => item.Id == id && item.RecipientId == recipientId);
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
            var index = items.FindIndex(item => item.Id == id && item.RecipientId == recipientId);
            if (index < 0 || (readAt is not null ? items[index].ReadAt is not null : items[index].ReadAt is null))
                return Task.FromResult(false);
            items[index] = items[index] with { ReadAt = readAt };
            return Task.FromResult(true);
        }
    }
}

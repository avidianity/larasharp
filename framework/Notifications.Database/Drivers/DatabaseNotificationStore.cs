using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Notifications.Drivers;

/// <summary>
/// Persists notifications in the <c>notifications</c> table using the <see cref="IDatabaseConnection"/> of the current scope.
/// </summary>
public sealed class DatabaseNotificationStore : INotificationStore, ISingleServerOnly
{
    private readonly PackageSqlFiles files;
    private readonly IDatabaseManager databases;

    public DatabaseNotificationStore(PackageSqlFiles files, IDatabaseManager databases)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(databases);
        this.files = files;
        this.databases = databases;
    }

    /// <summary>Gets who can reach the database backing this store.</summary>
    public StoreReach Reach => files.CentralReach;

    /// <inheritdoc />
    public bool IsSingleServerOnly => Reach != StoreReach.Everywhere;

    /// <inheritdoc />
    public string SingleServerReason => Reach == StoreReach.Process
        ? "DatabaseNotificationStore stores notifications in a database in process memory."
        : "DatabaseNotificationStore stores notifications in a database that other servers cannot reach.";

    /// <inheritdoc />
    public string SingleServerFix => "Set DB_CONNECTION to a database that all servers share, or register a shared INotificationStore.";

    /// <inheritdoc />
    public Task SaveAsync(StoredNotification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentException.ThrowIfNullOrWhiteSpace(notification.RecipientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(notification.Type);
        ArgumentNullException.ThrowIfNull(notification.Data);
        cancellationToken.ThrowIfCancellationRequested();
        return Sql().ExecuteAsync(
            "save",
            cancellationToken,
            ("id", notification.Id),
            ("recipient_id", notification.RecipientId),
            ("type", notification.Type),
            ("data", notification.Data),
            ("created_at", notification.CreatedAt),
            ("read_at", notification.ReadAt));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredNotification>> ListAsync(string recipientId, bool unreadOnly, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        var query = unreadOnly ? "list_unread" : "list_all";
        return await Sql().ListAsync(query, Read, cancellationToken, ("recipient_id", recipientId)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> MarkAsReadAsync(Guid id, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        return await Sql().ExecuteAsync(
            "mark_read",
            cancellationToken,
            ("id", id),
            ("recipient_id", recipientId),
            ("read_at", readAt)).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task<bool> MarkAsUnreadAsync(Guid id, string recipientId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        return await Sql().ExecuteAsync(
            "mark_unread",
            cancellationToken,
            ("id", id),
            ("recipient_id", recipientId)).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public Task<int> MarkAllAsReadAsync(string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        return Sql().ExecuteAsync(
            "mark_all_read",
            cancellationToken,
            ("recipient_id", recipientId),
            ("read_at", readAt));
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, string recipientId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        return await Sql().ExecuteAsync(
            "delete",
            cancellationToken,
            ("id", id),
            ("recipient_id", recipientId)).ConfigureAwait(false) > 0;
    }

    internal async Task<string?> CheckSchemaAsync(CancellationToken cancellationToken)
    {
        var rows = await files.Central(DatabaseNotificationServiceProvider.Package)
            .ListAsync("schema", static row => row.IsDBNull(0) ? null : row.GetString(0), cancellationToken)
            .ConfigureAwait(false);
        return rows.FirstOrDefault(static value => value is not null);
    }

    private EmbeddedSql Sql() => files.On(DatabaseNotificationServiceProvider.Package, databases.Connection());

    private static StoredNotification Read(DbDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.Get<DateTimeOffset>(4),
        reader.GetNullable<DateTimeOffset>(5));
}

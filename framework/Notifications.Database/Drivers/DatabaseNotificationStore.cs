using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Support;
using System.Data.Common;

namespace Larasharp.Framework.Notifications.Drivers;

/// <summary>
/// Persists notifications in the <c>notifications</c> table using the <see cref="IDatabaseConnection"/> of the current scope.
/// </summary>
public sealed class DatabaseNotificationStore : INotificationStore, ISingleServerOnly
{
    private const string TenantSetupMessage =
        "The table notifications is missing in the tenant database. " +
        "Set NOTIFICATIONS_MIGRATION_FOLDER=database/tenant/migrations, then run 'dotnet run --project app -- migrations:publish' and 'dotnet run --project app -- tenant:migrate'.";

    private const string CentralSetupMessage =
        "The table notifications is missing in the central database, and NOTIFICATIONS_MIGRATION_FOLDER names a folder for tenants. " +
        "Save inside a tenant, or set NOTIFICATIONS_MIGRATION_FOLDER=database/migrations and run 'dotnet run --project app -- migrations:publish' and 'dotnet run --project app -- migrate'.";

    private readonly PackageSqlFiles files;
    private readonly IDatabaseManager databases;
    private readonly DatabaseNotificationSettings settings;

    public DatabaseNotificationStore(PackageSqlFiles files, IDatabaseManager databases, DatabaseNotificationSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(databases);
        this.files = files;
        this.databases = databases;
        this.settings = settings ?? new DatabaseNotificationSettings();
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
        notification.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = notification.NormalizeTimestamps();
        return RunAsync(sql => sql.ExecuteAsync(
            "save",
            cancellationToken,
            ("id", normalized.Id),
            ("recipient_type", normalized.RecipientType),
            ("recipient_id", normalized.RecipientId),
            ("type", normalized.Type),
            ("data", normalized.Data),
            ("created_at", normalized.CreatedAt),
            ("read_at", normalized.ReadAt)));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredNotification>> ListAsync(
        string recipientType, string recipientId, bool unreadOnly, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientType);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        var query = unreadOnly ? "list_unread" : "list_all";
        return await RunAsync(sql => sql.ListAsync(
            query,
            Read,
            cancellationToken,
            ("recipient_type", recipientType),
            ("recipient_id", recipientId))).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> MarkAsReadAsync(
        Ulid id, string recipientType, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientType);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        return await RunAsync(sql => sql.ExecuteAsync(
            "mark_read",
            cancellationToken,
            ("id", id),
            ("recipient_type", recipientType),
            ("recipient_id", recipientId),
            ("read_at", StoredNotification.TruncateToMicroseconds(readAt)))).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public Task<bool> MarkAsUnreadAsync(
        Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken) =>
        ExecuteForRecipientAsync("mark_unread", id, recipientType, recipientId, cancellationToken);

    /// <inheritdoc />
    public Task<int> MarkAllAsReadAsync(
        string recipientType, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientType);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        return RunAsync(sql => sql.ExecuteAsync(
            "mark_all_read",
            cancellationToken,
            ("recipient_type", recipientType),
            ("recipient_id", recipientId),
            ("read_at", StoredNotification.TruncateToMicroseconds(readAt))));
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(
        Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken) =>
        ExecuteForRecipientAsync("delete", id, recipientType, recipientId, cancellationToken);

    private async Task<bool> ExecuteForRecipientAsync(
        string query, Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientType);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientId);
        cancellationToken.ThrowIfCancellationRequested();
        return await RunAsync(sql => sql.ExecuteAsync(
            query,
            cancellationToken,
            ("id", id),
            ("recipient_type", recipientType),
            ("recipient_id", recipientId))).ConfigureAwait(false) > 0;
    }

    internal async Task<string?> CheckSchemaAsync(CancellationToken cancellationToken)
    {
        var rows = await files.Central(DatabaseNotificationServiceProvider.Package)
            .ListAsync("schema", static row => row.IsDBNull(0) ? null : row.GetString(0), cancellationToken)
            .ConfigureAwait(false);
        return rows.FirstOrDefault(static value => value is not null);
    }

    private async Task<T> RunAsync<T>(Func<EmbeddedSql, Task<T>> work)
    {
        var connection = databases.Connection();
        var sql = files.On(DatabaseNotificationServiceProvider.Package, connection);
        try
        {
            return await work(sql).ConfigureAwait(false);
        }
        catch (CommandFailedException error) when (IsMissingInOtherDatabase(connection, error))
        {
            throw new CommandFailedException(settings.IsCentralTable ? TenantSetupMessage : CentralSetupMessage, error.InnerException);
        }
    }

    /// <summary>The commands of the package files help only when the folder belongs to the database that misses the table.</summary>
    private bool IsMissingInOtherDatabase(IDatabaseConnection connection, CommandFailedException error) =>
        settings.IsCentralTable != ReferenceEquals(connection, databases.CentralConnection())
        && error.InnerException is DbException dbError
        && connection.Driver.IsMissingTable(dbError);

    private static StoredNotification Read(DbDataReader reader) => new(
        reader.Get<Ulid>(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.Get<DateTimeOffset>(5),
        reader.GetNullable<DateTimeOffset>(6));
}

using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Drivers;
using Larasharp.Tests.Integration.Cache;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Integration.Notifications.Database;

/// <summary>Contract suite for <see cref="INotificationStore"/> across memory, PostgreSQL, and SQLite.</summary>
[Trait("Category", "Integration")]
public sealed class NotificationStoreContractTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task Memory() => VerifyAsync(new MemoryNotificationStore());

    [Fact]
    public async Task Sqlite()
    {
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
            new SqliteConnectionOptions("default", ":memory:"));
        await using var dbLifetime = databases.ConfigureAwait(true);
        await ApplyMigrationAsync(databases.CentralConnection(), "sqlite").ConfigureAwait(true);
        var files = new PackageSqlFiles(databases, DatabaseNotificationServiceProvider.Files);
        await using var filesLifetime = files.ConfigureAwait(true);

        await VerifyAsync(new DatabaseNotificationStore(files, databases)).ConfigureAwait(true);
        await AssertSqliteUsesIndexesAsync(databases.CentralConnection()).ConfigureAwait(true);
    }

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    public Task Postgres() => TemplateDatabase.RunFreshAsync(
        Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!, async connectionString =>
        {
            var central = new CentralPostgres(connectionString);
            await using var lifetime = central.ConfigureAwait(true);
            await ApplyMigrationAsync(central.Databases.CentralConnection(), "pgsql").ConfigureAwait(true);
            var files = new PackageSqlFiles(central.Databases, DatabaseNotificationServiceProvider.Files);
            await using var filesLifetime = files.ConfigureAwait(true);

            await VerifyAsync(new DatabaseNotificationStore(files, central.Databases)).ConfigureAwait(true);
            await AssertPostgresUsesIndexesAsync(central.Databases.CentralConnection()).ConfigureAwait(true);
        }, Token);

    internal static async Task VerifyAsync(INotificationStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var r1 = "recipient-" + Guid.NewGuid().ToString("N");
        var r2 = "recipient-" + Guid.NewGuid().ToString("N");

        var oldest = new StoredNotification(Guid.Parse("00000000-0000-7000-8000-000000000001"), r1, "alert", "plain text payload", BaseTime);
        var tieLow = new StoredNotification(Guid.Parse("00000000-0000-7000-8000-000000000010"), r1, "alert", """{"n":1}""", BaseTime.AddMinutes(1));
        var tieHigh = new StoredNotification(Guid.Parse("00000000-0000-7000-8000-0000000000ff"), r1, "alert", """{"n":2}""", BaseTime.AddMinutes(1));
        var other = new StoredNotification(Guid.Parse("00000000-0000-7000-8000-000000000099"), r2, "alert", "other-user", BaseTime.AddMinutes(2));

        // Insert out of order to verify ordering by created_at desc, id desc.
        await store.SaveAsync(tieLow, Token).ConfigureAwait(true);
        await store.SaveAsync(oldest, Token).ConfigureAwait(true);
        await store.SaveAsync(tieHigh, Token).ConfigureAwait(true);
        await store.SaveAsync(other, Token).ConfigureAwait(true);

        var all = await store.ListAsync(r1, unreadOnly: false, Token).ConfigureAwait(true);
        Assert.Equal([tieHigh.Id, tieLow.Id, oldest.Id], all.Select(static item => item.Id));
        Assert.Equal("plain text payload", all[^1].Data);

        // Recipient isolation on read/unread/delete.
        Assert.False(await store.MarkAsReadAsync(other.Id, r1, BaseTime.AddMinutes(5), Token).ConfigureAwait(true));
        Assert.False(await store.MarkAsUnreadAsync(other.Id, r1, Token).ConfigureAwait(true));
        Assert.False(await store.DeleteAsync(other.Id, r1, Token).ConfigureAwait(true));

        // Mark read, idempotent false on repeat, unread filter.
        var readAt = BaseTime.AddMinutes(5);
        Assert.True(await store.MarkAsReadAsync(tieHigh.Id, r1, readAt, Token).ConfigureAwait(true));
        Assert.False(await store.MarkAsReadAsync(tieHigh.Id, r1, readAt.AddMinutes(1), Token).ConfigureAwait(true));
        var unread = await store.ListAsync(r1, unreadOnly: true, Token).ConfigureAwait(true);
        Assert.Equal([tieLow.Id, oldest.Id], unread.Select(static item => item.Id));

        // Repeated save keeps one row, preserves read_at, and never touches another recipient.
        await store.SaveAsync(tieHigh with { Data = "overwritten", ReadAt = null }, Token).ConfigureAwait(true);
        await store.SaveAsync(tieHigh with { RecipientId = r2, Data = "stolen", ReadAt = null }, Token).ConfigureAwait(true);
        var afterRepeat = await store.ListAsync(r1, unreadOnly: false, Token).ConfigureAwait(true);
        Assert.Equal(3, afterRepeat.Count);
        Assert.Equal("""{"n":2}""", afterRepeat[0].Data);
        Assert.Equal(readAt, afterRepeat[0].ReadAt);
        Assert.Single(await store.ListAsync(r2, unreadOnly: false, Token).ConfigureAwait(true));

        // MarkAsUnreadAsync and MarkAllAsReadAsync.
        Assert.True(await store.MarkAsUnreadAsync(tieHigh.Id, r1, Token).ConfigureAwait(true));
        Assert.False(await store.MarkAsUnreadAsync(tieHigh.Id, r1, Token).ConfigureAwait(true));
        Assert.Equal(3, await store.MarkAllAsReadAsync(r1, readAt.AddMinutes(2), Token).ConfigureAwait(true));
        Assert.Equal(0, await store.MarkAllAsReadAsync(r1, readAt.AddMinutes(3), Token).ConfigureAwait(true));
        Assert.Empty(await store.ListAsync(r1, unreadOnly: true, Token).ConfigureAwait(true));

        // DeleteAsync.
        Assert.True(await store.DeleteAsync(oldest.Id, r1, Token).ConfigureAwait(true));
        Assert.False(await store.DeleteAsync(oldest.Id, r1, Token).ConfigureAwait(true));
        Assert.Equal([tieHigh.Id, tieLow.Id], (await store.ListAsync(r1, unreadOnly: false, Token).ConfigureAwait(true)).Select(static item => item.Id));
    }

    internal static async Task ApplyMigrationAsync(IDatabaseConnection connection, string driver)
    {
        var resource = $"Larasharp.Framework.Notifications.Sql.{driver}.migrations.1_create_notifications_table.sql";
        using var stream = typeof(DatabaseNotificationStore).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var up = (await reader.ReadToEndAsync(Token).ConfigureAwait(true)).Split("-- +migrate Down", StringSplitOptions.None)[0];
        await connection.ExecuteAsync(SqlQuery.Raw(up), Token).ConfigureAwait(true);
    }

    private static async Task AssertSqliteUsesIndexesAsync(IDatabaseConnection connection)
    {
        var allPlan = await connection.QueryAsync(
            SqlQuery.Raw("explain query plan select id, recipient_id, type, data, created_at, read_at from notifications where recipient_id = 'r' order by created_at desc, id desc"),
            static row => row.GetString(3), Token).ConfigureAwait(true);
        Assert.Contains(allPlan, static line => line.Contains("notifications_recipient_created", StringComparison.Ordinal));

        var unreadPlan = await connection.QueryAsync(
            SqlQuery.Raw("explain query plan select id, recipient_id, type, data, created_at, read_at from notifications where recipient_id = 'r' and read_at is null order by created_at desc, id desc"),
            static row => row.GetString(3), Token).ConfigureAwait(true);
        Assert.Contains(unreadPlan, static line => line.Contains("notifications_recipient_unread", StringComparison.Ordinal));
    }

    private static async Task AssertPostgresUsesIndexesAsync(IDatabaseConnection connection)
    {
        await connection.TransactionAsync(async _ =>
        {
            await connection.ExecuteAsync(SqlQuery.Raw("set local enable_seqscan = off"), Token).ConfigureAwait(true);
            var allPlan = await connection.QueryAsync(
                SqlQuery.Raw("explain select id, recipient_id, type, data, created_at, read_at from framework.notifications where recipient_id = 'r' order by created_at desc, id desc"),
                static row => row.GetString(0), Token).ConfigureAwait(true);
            Assert.Contains(allPlan, static line => line.Contains("notifications_recipient_created", StringComparison.Ordinal));

            var unreadPlan = await connection.QueryAsync(
                SqlQuery.Raw("explain select id, recipient_id, type, data, created_at, read_at from framework.notifications where recipient_id = 'r' and read_at is null order by created_at desc, id desc"),
                static row => row.GetString(0), Token).ConfigureAwait(true);
            Assert.Contains(unreadPlan, static line => line.Contains("notifications_recipient_unread", StringComparison.Ordinal));
        }, cancellationToken: Token).ConfigureAwait(true);
    }
}

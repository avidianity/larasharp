using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Drivers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Integration.Cache;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Integration.Notifications.Database;

/// <summary>Contract suite for <see cref="INotificationStore"/> across memory, PostgreSQL, and SQLite.</summary>
[Trait("Category", "Integration")]
public sealed class NotificationStoreContractTests
{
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
            await AssertPostgresColumnTypesAsync(central.Databases.CentralConnection()).ConfigureAwait(true);
        }, Token);

    internal static Task VerifyAsync(INotificationStore store) =>
        DriverContracts.VerifyNotificationStoreAsync(() => store, Token);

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
            SqlQuery.Raw("explain query plan select id, recipient_type, recipient_id, type, data, created_at, read_at from notifications where recipient_type = 'user' and recipient_id = 'r' order by created_at desc, id desc"),
            static row => row.GetString(3), Token).ConfigureAwait(true);
        Assert.Contains(allPlan, static line => line.Contains("notifications_recipient_created", StringComparison.Ordinal));

        var unreadPlan = await connection.QueryAsync(
            SqlQuery.Raw("explain query plan select id, recipient_type, recipient_id, type, data, created_at, read_at from notifications where recipient_type = 'user' and recipient_id = 'r' and read_at is null order by created_at desc, id desc"),
            static row => row.GetString(3), Token).ConfigureAwait(true);
        Assert.Contains(unreadPlan, static line => line.Contains("notifications_recipient_unread", StringComparison.Ordinal));
    }

    private static async Task AssertPostgresUsesIndexesAsync(IDatabaseConnection connection)
    {
        await connection.TransactionAsync(async _ =>
        {
            await connection.ExecuteAsync(SqlQuery.Raw("set local enable_seqscan = off"), Token).ConfigureAwait(true);
            var allPlan = await connection.QueryAsync(
                SqlQuery.Raw("explain select id, recipient_type, recipient_id, type, data::text, created_at, read_at from framework.notifications where recipient_type = 'user' and recipient_id = 'r' order by created_at desc, id desc"),
                static row => row.GetString(0), Token).ConfigureAwait(true);
            Assert.Contains(allPlan, static line => line.Contains("notifications_recipient_created", StringComparison.Ordinal));

            var unreadPlan = await connection.QueryAsync(
                SqlQuery.Raw("explain select id, recipient_type, recipient_id, type, data::text, created_at, read_at from framework.notifications where recipient_type = 'user' and recipient_id = 'r' and read_at is null order by created_at desc, id desc"),
                static row => row.GetString(0), Token).ConfigureAwait(true);
            Assert.Contains(unreadPlan, static line => line.Contains("notifications_recipient_unread", StringComparison.Ordinal));
        }, cancellationToken: Token).ConfigureAwait(true);
    }

    private static async Task AssertPostgresColumnTypesAsync(IDatabaseConnection connection)
    {
        var types = await connection.QueryAsync(
            SqlQuery.Raw("select column_name, data_type from information_schema.columns where table_schema = 'framework' and table_name = 'notifications'"),
            static row => (row.GetString(0), row.GetString(1)), Token).ConfigureAwait(true);
        var map = types.ToDictionary(static t => t.Item1, static t => t.Item2, StringComparer.Ordinal);
        Assert.Equal("text", map["id"]);
        Assert.Equal("text", map["recipient_type"]);
        Assert.Equal("text", map["recipient_id"]);
        Assert.Equal("jsonb", map["data"]);
    }
}

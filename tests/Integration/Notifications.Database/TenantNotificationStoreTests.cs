using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Support;
using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Tenancy;
using Larasharp.Tests.Support.Notifications;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Integration.Notifications.Database;

/// <summary>Verifies tenant database isolation, transaction rollback, and queued retries for <see cref="INotificationStore"/>.</summary>
[Trait("Category", "Integration")]
public sealed class TenantNotificationStoreTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;
    private static readonly Recipient User = new("user-1");

    [DatabaseTheory, EveryDatabase]
    public Task TenantIsolationAndTransactionRollback(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(true);
        await app.UseAsync(async services =>
        {
            await MigrateTenantsAsync(services, driver, "aa", "bb").ConfigureAwait(true);
            // Central database has no notifications table: proving writes land only in tenant databases.
            var idA = Ulid.New();
            var idB = Ulid.New();
            var rolledBackId = Ulid.New();

            await TenancyWorkspace.InTenantAsync(services, "aa", async tenant =>
            {
                var store = tenant.GetRequiredService<INotificationStore>();
                await store.SaveAsync(new StoredNotification(idA, "user", "user-1", "notice", """{"from":"aa"}""", DateTimeOffset.UtcNow), Token).ConfigureAwait(true);

                // Rolled back transaction must discard the saved notification.
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    tenant.GetRequiredService<IDatabaseConnection>().TransactionAsync(async _ =>
                    {
                        await store.SaveAsync(new StoredNotification(rolledBackId, "user", "user-1", "notice", """{"from":"rolled-back"}""", DateTimeOffset.UtcNow), Token).ConfigureAwait(true);
                        Assert.Equal(2, (await store.ListAsync("user", "user-1", unreadOnly: false, Token).ConfigureAwait(true)).Count);
                        throw new InvalidOperationException("rollback");
                    }, cancellationToken: Token)).ConfigureAwait(true);
            }).ConfigureAwait(true);

            await TenancyWorkspace.InTenantAsync(services, "bb", async tenant =>
            {
                var store = tenant.GetRequiredService<INotificationStore>();
                await store.SaveAsync(new StoredNotification(idB, "user", "user-1", "notice", """{"from":"bb"}""", DateTimeOffset.UtcNow), Token).ConfigureAwait(true);

                // Tenant bb cannot see, mark, or delete tenant aa's notification.
                var list = await store.ListAsync("user", "user-1", unreadOnly: false, Token).ConfigureAwait(true);
                Assert.Equal([idB], list.Select(static item => item.Id));
                Assert.False(await store.MarkAsReadAsync(idA, "user", "user-1", DateTimeOffset.UtcNow, Token).ConfigureAwait(true));
                Assert.False(await store.DeleteAsync(idA, "user", "user-1", Token).ConfigureAwait(true));
            }).ConfigureAwait(true);

            await TenancyWorkspace.InTenantAsync(services, "aa", async tenant =>
            {
                var store = tenant.GetRequiredService<INotificationStore>();
                var list = await store.ListAsync("user", "user-1", unreadOnly: false, Token).ConfigureAwait(true);
                var item = Assert.Single(list);
                Assert.Equal(idA, item.Id);
                Assert.Null(item.ReadAt);
            }).ConfigureAwait(true);
        }, new NotificationsInFolder(NotificationsInFolder.Tenant)).ConfigureAwait(true);
    });

    [DatabaseTheory, EveryQueue]
    public Task QueuedAndRepeatedNotificationJobsStayInTenantDatabase(string database, string connection) =>
        TenantQueue.RunAsync(database, connection, async app =>
        {
            await MigrateTenantsAsync(app.Services, database, "aa", "bb").ConfigureAwait(true);
            SendNotificationJob? repeatedJob = null;

            await TenancyWorkspace.InTenantAsync(app.Services, "aa", async services =>
            {
                await services.GetRequiredService<INotifier>().SendAsync(User, new TenantDbNotice { Body = "queued-aa" }, Token).ConfigureAwait(true);
                repeatedJob = new SendNotificationJob
                {
                    Channel = Notification.Database,
                    Recipient = User,
                    Notification = JobRegistry.NameOf(typeof(TenantDbNotice)),
                    Data = JobRegistry.Serialize(new TenantDbNotice { Body = "repeated-aa" }),
                    NotificationId = Ulid.New(),
                };
                var queue = services.GetRequiredService<QueueManager>();
                await queue.DispatchAsync(repeatedJob, new DispatchOptions(), Token).ConfigureAwait(true);
            }).ConfigureAwait(true);

            await TenancyWorkspace.InTenantAsync(app.Services, "bb", async services =>
            {
                await services.GetRequiredService<INotifier>().SendAsync(User, new TenantDbNotice { Body = "queued-bb" }, Token).ConfigureAwait(true);
            }).ConfigureAwait(true);

            await app.DrainAsync().ConfigureAwait(true);

            // Mark the repeated notification as read, then dispatch the exact same job again (simulating a retry).
            await TenancyWorkspace.InTenantAsync(app.Services, "aa", async services =>
            {
                var store = services.GetRequiredService<INotificationStore>();
                Assert.True(await store.MarkAsReadAsync(repeatedJob!.NotificationId!.Value, Recipient.DefaultType, "user-1", app.Clock.GetUtcNow(), Token).ConfigureAwait(true));
                await services.GetRequiredService<QueueManager>().DispatchAsync(repeatedJob!, new DispatchOptions(), Token).ConfigureAwait(true);
            }).ConfigureAwait(true);

            await app.DrainAsync().ConfigureAwait(true);

            await TenancyWorkspace.InTenantAsync(app.Services, "aa", async services =>
            {
                var list = await services.GetRequiredService<INotificationStore>().ListAsync(Recipient.DefaultType, "user-1", unreadOnly: false, Token).ConfigureAwait(true);
                Assert.Equal(["queued-aa", "repeated-aa"], list.Select(static item => JsonNode.Parse(item.Data)!["body"]!.GetValue<string>()).Order(StringComparer.Ordinal));
                var repeated = list.Single(item => item.Id == repeatedJob!.NotificationId);
                Assert.NotNull(repeated.ReadAt);
            }).ConfigureAwait(true);

            await TenancyWorkspace.InTenantAsync(app.Services, "bb", async services =>
            {
                var list = await services.GetRequiredService<INotificationStore>().ListAsync(Recipient.DefaultType, "user-1", unreadOnly: false, Token).ConfigureAwait(true);
                var item = Assert.Single(list);
                Assert.Equal("queued-bb", JsonNode.Parse(item.Data)!["body"]!.GetValue<string>());
            }).ConfigureAwait(true);
        }, new TenantDatabaseNotificationModule());

    [DatabaseTheory, EveryDatabase]
    public Task MissingTenantTableWithDefaultFolderNamesSettingAndCommandsAndFollowingThemFixesSave(string driver) =>
        TenancyDrivers.RunAsync(driver, async app =>
        {
            await app.CreateTenantsAsync("aa").ConfigureAwait(true);
            // Step 1: central table exists (default folder), tenant table does not -> save in tenant fails with actionable error.
            await app.UseAsync(async services =>
            {
                await NotificationStoreContractTests.ApplyMigrationAsync(services.GetRequiredService<IDatabaseManager>().CentralConnection(), driver).ConfigureAwait(true);
                Larasharp.Framework.Console.CommandFailedException? error = null;
                await TenancyWorkspace.InTenantAsync(services, "aa", async tenant =>
                {
                    error = await Assert.ThrowsAsync<Larasharp.Framework.Console.CommandFailedException>(() =>
                        tenant.GetRequiredService<INotificationStore>().SaveAsync(
                            new StoredNotification(Ulid.New(), "user", "user-1", "notice", """{"msg":"hello"}""", DateTimeOffset.UtcNow), Token)).ConfigureAwait(true);
                }).ConfigureAwait(true);
                Assert.NotNull(error);
                Assert.Contains("NOTIFICATIONS_MIGRATION_FOLDER=database/tenant/migrations", error.Message, StringComparison.Ordinal);
                Assert.Contains("migrations:publish", error.Message, StringComparison.Ordinal);
                Assert.Contains("tenant:migrate", error.Message, StringComparison.Ordinal);
            }, new DatabaseNotificationServiceProvider()).ConfigureAwait(true);

            // Step 2: follow the error literally -> set NOTIFICATIONS_MIGRATION_FOLDER=database/tenant/migrations, publish, migrate tenant, save works.
            await app.UseAsync(async services =>
            {
                var files = services.GetRequiredService<PackageSqlFiles>();
                var published = await files.PublishAsync(app.Root, Token, DatabaseNotificationServiceProvider.Package).ConfigureAwait(true);
                Assert.Equal($"database/tenant/migrations/{driver}", Assert.Single(published).Folder);

                await TenancyWorkspace.InTenantAsync(services, "aa", async tenant =>
                {
                    var runner = new Larasharp.Framework.Database.Migrations.MigrationRunner(
                        tenant.GetRequiredService<IDatabaseConnection>(), Path.Combine(app.Root, "database/tenant"));
                    _ = await runner.MigrateAsync(new MigrationOptions { RequireHistoryTriggers = false }, Token).ConfigureAwait(true);
                    var store = tenant.GetRequiredService<INotificationStore>();
                    var id = Ulid.New();
                    await store.SaveAsync(new StoredNotification(id, "user", "user-1", "notice", """{"msg":"after-fix"}""", DateTimeOffset.UtcNow), Token).ConfigureAwait(true);
                    var saved = Assert.Single(await store.ListAsync("user", "user-1", unreadOnly: true, Token).ConfigureAwait(true));
                    Assert.Equal("after-fix", JsonNode.Parse(saved.Data)!["msg"]!.GetValue<string>());
                }).ConfigureAwait(true);

                // The table exists only in the tenant databases now, and the tenant commands cannot create the central one.
                var central = services.GetRequiredService<IDatabaseManager>().CentralConnection();
                await central.ExecuteAsync(SqlQuery.Raw(driver == "pgsql" ? "drop table framework.notifications" : "drop table notifications"), Token).ConfigureAwait(true);
                var error = await Assert.ThrowsAsync<Larasharp.Framework.Console.CommandFailedException>(() =>
                    services.GetRequiredService<INotificationStore>().ListAsync("user", "user-1", unreadOnly: false, Token)).ConfigureAwait(true);
                Assert.Contains("NOTIFICATIONS_MIGRATION_FOLDER=database/migrations", error.Message, StringComparison.Ordinal);
                Assert.Contains("'dotnet run --project app -- migrate'", error.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("tenant:migrate", error.Message, StringComparison.Ordinal);
            }, new NotificationsInFolder(NotificationsInFolder.Tenant)).ConfigureAwait(true);
        });

    private static void ConfigureTenantNotifications(IServiceCollection services) =>
        new NotificationsInFolder(NotificationsInFolder.Tenant).Register(services);

    private static async Task MigrateTenantsAsync(IServiceProvider services, string driver, params string[] codes)
    {
        foreach (var code in codes)
        {
            await TenancyWorkspace.InTenantAsync(services, code, tenant =>
                NotificationStoreContractTests.ApplyMigrationAsync(tenant.GetRequiredService<IDatabaseConnection>(), driver)).ConfigureAwait(true);
        }
    }

    private sealed class TenantDatabaseNotificationModule : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            var registry = (JobRegistry)services.Last(static service => service.ServiceType == typeof(JobRegistry)).ImplementationInstance!;
            registry.Add(typeof(TenantDbNotice));
            ConfigureTenantNotifications(services);
        }
    }

    private sealed class TenantDbNotice : Notification
    {
        public string Body { get; init; } = "";
        public override IReadOnlyList<string> Via(Recipient recipient) => [Database];
        public override DatabaseMessage ToDatabase(Recipient recipient, NotificationFormat format) =>
            new(JsonSerializer.Serialize(new { body = Body }));
    }
}

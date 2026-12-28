using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Integration.Cache;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Notifications;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Notifications.Database;

/// <summary>Verifies migration publishing, startup checks, and low-privilege PostgreSQL roles.</summary>
[Trait("Category", "Integration")]
public sealed class DatabaseNotificationLifecycleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishTwiceAndMigrateWorkOnSqliteIncludingTenantFolder()
    {
        using var workspace = new TempWorkspace();
        var dbPath = workspace.PathOf("app.sqlite");
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
            new SqliteConnectionOptions("default", dbPath));
        await using var dbLifetime = databases.ConfigureAwait(true);

        // Tenant migration folder writes into database/tenant/migrations/sqlite and does not demand central table.
        var tenantProvider = BuildServices(databases, new NotificationsInFolder(NotificationsInFolder.Tenant)).BuildServiceProvider();
        await using (tenantProvider.ConfigureAwait(true))
        {
            var health = await tenantProvider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token).ConfigureAwait(true);
            Assert.Equal(HealthStatus.Healthy, health.Status);
            var files = tenantProvider.GetRequiredService<PackageSqlFiles>();
            var published = await files.PublishAsync(workspace.Root, Token, DatabaseNotificationServiceProvider.Package).ConfigureAwait(true);
            var file = Assert.Single(published);
            Assert.True(file.IsNew);
            Assert.Equal("database/tenant/migrations/sqlite", file.Folder);
            Assert.False(Assert.Single(await files.PublishAsync(workspace.Root, Token, DatabaseNotificationServiceProvider.Package).ConfigureAwait(true)).IsNew);
        }

        // Central folder fails health check until published and migrated.
        var provider = BuildServices(databases, new DatabaseNotificationServiceProvider()).BuildServiceProvider();
        await using var providerLifetime = provider.ConfigureAwait(true);
        Assert.Equal(HealthStatus.Unhealthy, (await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token).ConfigureAwait(true)).Status);

        var centralFiles = provider.GetRequiredService<PackageSqlFiles>();
        Assert.True(Assert.Single(await centralFiles.PublishAsync(workspace.Root, Token, DatabaseNotificationServiceProvider.Package).ConfigureAwait(true)).IsNew);
        var runner = new MigrationRunner(databases.CentralConnection(), Path.Combine(workspace.Root, "database"));
        var output = await runner.MigrateAsync(cancellationToken: Token).ConfigureAwait(true);
        Assert.Contains("create_notifications_table", output, StringComparison.Ordinal);

        Assert.Equal(HealthStatus.Healthy, (await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token).ConfigureAwait(true)).Status);
        var store = Assert.IsType<DatabaseNotificationStore>(provider.GetRequiredService<INotificationStore>());
        await store.SaveAsync(new StoredNotification(Ulid.New(), "user", "u1", "alert", """{"db":"sqlite"}""", DateTimeOffset.UtcNow), Token).ConfigureAwait(true);
        Assert.Single(await store.ListAsync("user", "u1", unreadOnly: false, Token).ConfigureAwait(true));
    }

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    public Task StartupCheckPublishMigrateAndLowPrivilegeRoleWorkOnPostgres() => TemplateDatabase.RunFreshAsync(
        Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!, async connectionString =>
        {
            using var workspace = new TempWorkspace();
            var central = new CentralPostgres(connectionString);
            await using var lifetime = central.ConfigureAwait(true);

            // 1. Startup without the table fails and names the table and both commands.
            var services = BuildServices(central.Databases, new DatabaseNotificationServiceProvider());
            var provider = services.BuildServiceProvider();
            await using (provider.ConfigureAwait(true))
            {
                var health = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token).ConfigureAwait(true);
                Assert.Equal(HealthStatus.Unhealthy, health.Status);
                var message = health.Entries["notifications"].Description!;
                Assert.Contains("framework.notifications is missing", message, StringComparison.Ordinal);
                Assert.Contains("dotnet run --project app -- migrations:publish", message, StringComparison.Ordinal);
                Assert.Contains("dotnet run --project app -- migrate", message, StringComparison.Ordinal);

                // 2. migrations:publish writes create_notifications_table once; second run writes nothing.
                var files = provider.GetRequiredService<PackageSqlFiles>();
                var first = await files.PublishAsync(workspace.Root, Token, DatabaseNotificationServiceProvider.Package).ConfigureAwait(true);
                var created = Assert.Single(first);
                Assert.True(created.IsNew);
                Assert.EndsWith("_create_notifications_table.sql", created.File, StringComparison.Ordinal);
                Assert.Equal("database/migrations/pgsql", created.Folder);

                var second = await files.PublishAsync(workspace.Root, Token, DatabaseNotificationServiceProvider.Package).ConfigureAwait(true);
                Assert.False(Assert.Single(second).IsNew);

                // 3. Running migrate on the published folder creates the table; startup then succeeds.
                const string history = "20260101000000_history.sql";
                File.Copy(
                    Path.Combine(AppContext.BaseDirectory, "database", "migrations", "pgsql", history),
                    Path.Combine(workspace.Root, "database", "migrations", "pgsql", history));
                var runner = new MigrationRunner(central.Databases.CentralConnection(), Path.Combine(workspace.Root, "database"));
                var output = await runner.MigrateAsync(cancellationToken: Token).ConfigureAwait(true);
                Assert.Contains("create_notifications_table", output, StringComparison.Ordinal);

                var ready = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token).ConfigureAwait(true);
                Assert.Equal(HealthStatus.Healthy, ready.Status);
            }

            // 4. A PostgreSQL role without CREATE privilege can start and use the store.
            var role = "notif_" + Guid.NewGuid().ToString("N");
            var login = new NpgsqlConnectionStringBuilder(connectionString) { Username = role, Password = Guid.NewGuid().ToString("N") };
            await ExecuteAsync(central.Source, $"create role {role} login password '{login.Password}'").ConfigureAwait(true);
            try
            {
                await ExecuteAsync(central.Source, $"grant usage on schema framework to {role}").ConfigureAwait(true);
                await ExecuteAsync(central.Source, $"grant select, insert, update, delete on framework.notifications to {role}").ConfigureAwait(true);

                var limited = new CentralPostgres(login.ConnectionString);
                await using var limitedLifetime = limited.ConfigureAwait(true);
                var limitedProvider = BuildServices(limited.Databases, new DatabaseNotificationServiceProvider()).BuildServiceProvider();
                await using var limitedProviderLifetime = limitedProvider.ConfigureAwait(true);
                var health = await limitedProvider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token).ConfigureAwait(true);
                Assert.Equal(HealthStatus.Healthy, health.Status);

                var store = limitedProvider.GetRequiredService<INotificationStore>();
                var id = Ulid.New();
                await store.SaveAsync(new StoredNotification(id, "user", "u1", "alert", """{"status":"ok"}""", DateTimeOffset.UtcNow), Token).ConfigureAwait(true);
                Assert.Single(await store.ListAsync("user", "u1", unreadOnly: true, Token).ConfigureAwait(true));
                Assert.True(await store.MarkAsReadAsync(id, "user", "u1", DateTimeOffset.UtcNow, Token).ConfigureAwait(true));
                Assert.True(await store.DeleteAsync(id, "user", "u1", Token).ConfigureAwait(true));
            }
            finally
            {
                await ExecuteAsync(central.Source, $"drop owned by {role}; drop role {role}").ConfigureAwait(true);
            }
        }, Token);

    private static ServiceCollection BuildServices(IDatabaseManager databases, IServiceProviderModule module)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(databases);
        services.AddSingleton<PackageSqlFiles>();
        module.Register(services);
        return services;
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
    }
}

using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Notifications;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications.Database;

public sealed class DatabaseNotificationAdapterUnitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SettingsReadNormalizeValidateAndSupportCodeOverride()
    {
        Assert.Throws<ArgumentNullException>(() => DatabaseNotificationSettings.Read(null!));
        var defaults = DatabaseNotificationSettings.Read(new Env(new Dictionary<string, string>(StringComparer.Ordinal)));
        Assert.Equal("database/migrations", defaults.MigrationFolder);
        Assert.True(defaults.IsCentralTable);

        var env = new Env(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NOTIFICATIONS_MIGRATION_FOLDER"] = " database\\tenant\\migrations/ ",
        });
        var tenant = DatabaseNotificationSettings.Read(env);
        Assert.Equal("database/tenant/migrations", tenant.NormalizedMigrationFolder);
        Assert.False(tenant.IsCentralTable);

        // Point 6: ./database/migrations and database/./migrations normalize to the central folder.
        Assert.True((new DatabaseNotificationSettings { MigrationFolder = "./database/migrations" }).IsCentralTable);
        Assert.True((new DatabaseNotificationSettings { MigrationFolder = "database/./migrations/" }).IsCentralTable);
        Assert.Equal("database/migrations", (new DatabaseNotificationSettings { MigrationFolder = "./database//migrations" }).NormalizedMigrationFolder);

        await using var empty = new ServiceCollection().BuildServiceProvider();
        tenant.Check(empty);
        Assert.Throws<ArgumentNullException>(() => tenant.Check(null!));

        foreach (var invalid in new[] { null!, "", "   ", ".", "./", "/abs/path", "../escape", "database/../escape" })
            Assert.Throws<InvalidDataException>(() => (new DatabaseNotificationSettings { MigrationFolder = invalid }).Check(empty));

        var services = new ServiceCollection();
        new NotificationsInFolder(NotificationsInFolder.Tenant).Register(services);
        await using var provider = services.BuildServiceProvider();
        var configured = provider.GetRequiredService<DatabaseNotificationSettings>();
        Assert.Equal("database/tenant/migrations", configured.MigrationFolder);
        Assert.All(provider.GetServices<PackageSql>(), static sql =>
        {
            Assert.Equal("database/tenant/migrations", sql.MigrationFolder);
            Assert.Contains("tenant:migrate", sql.NextStep, StringComparison.Ordinal);
            Assert.Contains("tenant:migrate", sql.MissingTableMessage!, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task ProviderRegistersStoreRespectsApplicationOverrideAndValidatesNulls()
    {
        var module = new DatabaseNotificationServiceProvider();
        Assert.Throws<ArgumentNullException>(() => module.Register(null!));

        var missingDatabase = new ServiceCollection();
        module.Register(missingDatabase);
        await using (var missing = missingDatabase.BuildServiceProvider())
            Assert.Throws<InvalidOperationException>(() => missing.GetRequiredService<INotificationStore>());

        var custom = new ServiceCollection();
        custom.AddSingleton<INotificationStore, MemoryNotificationStore>();
        module.Register(custom);
        await using (var services = custom.BuildServiceProvider())
        {
            Assert.IsType<MemoryNotificationStore>(services.GetRequiredService<INotificationStore>());
            Assert.All(services.GetServices<PackageSql>(), static sql => Assert.False(sql.IsRequired));
            Assert.False(DatabaseOptions.IsRequired(services));
        }

        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        var servicesWithDb = central.AddTo(new ServiceCollection());
        module.Register(servicesWithDb);
        await using var built = servicesWithDb.BuildServiceProvider();
        var store = Assert.IsType<DatabaseNotificationStore>(built.GetRequiredService<INotificationStore>());
        Assert.True(DatabaseOptions.IsRequired(built));
        Assert.Equal((StoreReach.Everywhere, false, 2), (store.Reach, store.IsSingleServerOnly, built.GetServices<PackageSql>().Count()));
    }

    [Fact]
    public async Task StoreValidatesArgumentsAndReportsSingleServerReachForSqlite()
    {
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
            new SqliteConnectionOptions("default", ":memory:"));
        await using var dbLifetime = databases.ConfigureAwait(true);
        var files = new PackageSqlFiles(databases, DatabaseNotificationServiceProvider.Files);
        await using var filesLifetime = files.ConfigureAwait(true);

        Assert.Throws<ArgumentNullException>(() => new DatabaseNotificationStore(null!, databases));
        Assert.Throws<ArgumentNullException>(() => new DatabaseNotificationStore(files, null!));

        var memoryStore = new DatabaseNotificationStore(files, databases);
        Assert.Equal(StoreReach.Process, memoryStore.Reach);
        Assert.True(memoryStore.IsSingleServerOnly);
        Assert.Contains("process memory", memoryStore.SingleServerReason, StringComparison.Ordinal);
        Assert.Contains("DB_CONNECTION", memoryStore.SingleServerFix, StringComparison.Ordinal);

        await Assert.ThrowsAsync<ArgumentNullException>(() => memoryStore.SaveAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.SaveAsync(new StoredNotification(Ulid.New(), " ", "u1", "t", "{}", DateTimeOffset.UtcNow), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.SaveAsync(new StoredNotification(Ulid.New(), "user", " ", "t", "{}", DateTimeOffset.UtcNow), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.SaveAsync(new StoredNotification(Ulid.New(), "user", "u1", " ", "{}", DateTimeOffset.UtcNow), Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => memoryStore.SaveAsync(new StoredNotification(Ulid.New(), "user", "u1", "t", null!, DateTimeOffset.UtcNow), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.SaveAsync(new StoredNotification(Ulid.New(), "user", "u1", "t", "not json", DateTimeOffset.UtcNow), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.ListAsync(" ", "u1", false, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.ListAsync("user", " ", false, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.MarkAsReadAsync(Ulid.New(), " ", "u1", DateTimeOffset.UtcNow, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.MarkAsReadAsync(Ulid.New(), "user", " ", DateTimeOffset.UtcNow, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.MarkAsUnreadAsync(Ulid.New(), " ", "u1", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.MarkAsUnreadAsync(Ulid.New(), "user", " ", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.MarkAllAsReadAsync(" ", "u1", DateTimeOffset.UtcNow, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.MarkAllAsReadAsync("user", " ", DateTimeOffset.UtcNow, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.DeleteAsync(Ulid.New(), " ", "u1", Token));
        await Assert.ThrowsAsync<ArgumentException>(() => memoryStore.DeleteAsync(Ulid.New(), "user", " ", Token));

        var filePath = Path.Combine(Path.GetTempPath(), $"larasharp-notif-{Guid.NewGuid():N}.sqlite");
        var fileDb = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
            new SqliteConnectionOptions("default", filePath));
        await using var fileDbLifetime = fileDb.ConfigureAwait(true);
        var fileFiles = new PackageSqlFiles(fileDb, DatabaseNotificationServiceProvider.Files);
        await using var fileFilesLifetime = fileFiles.ConfigureAwait(true);
        var fileStore = new DatabaseNotificationStore(fileFiles, fileDb);
        Assert.Equal(StoreReach.Machine, fileStore.Reach);
        Assert.True(fileStore.IsSingleServerOnly);
        Assert.Contains("other servers cannot reach", fileStore.SingleServerReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HealthCheckSkipsCustomStoreUnconfiguredDatabaseAndTenantFolder()
    {
        // Unconfigured database -> healthy.
        var unconfigured = new ServiceCollection();
        unconfigured.AddLogging();
        unconfigured.AddSingleton(DatabaseOptions.Read(new Env(new Dictionary<string, string>(StringComparer.Ordinal))));
        new DatabaseNotificationServiceProvider().Register(unconfigured);
        await using (var services = unconfigured.BuildServiceProvider())
        {
            var result = await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token);
            Assert.Equal(HealthStatus.Healthy, result.Status);
        }

        // Custom store wins -> healthy.
        var custom = new ServiceCollection();
        custom.AddLogging();
        custom.AddSingleton<INotificationStore, MemoryNotificationStore>();
        new DatabaseNotificationServiceProvider().Register(custom);
        await using (var services = custom.BuildServiceProvider())
        {
            var result = await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token);
            Assert.Equal(HealthStatus.Healthy, result.Status);
        }

        // Tenant migration folder -> does not demand central table.
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
            new SqliteConnectionOptions("default", ":memory:"));
        await using var dbLifetime = databases.ConfigureAwait(true);
        var tenantServices = new ServiceCollection();
        tenantServices.AddLogging();
        tenantServices.AddSingleton<IDatabaseManager>(databases);
        tenantServices.AddSingleton<PackageSqlFiles>();
        new NotificationsInFolder(NotificationsInFolder.Tenant).Register(tenantServices);
        await using (var services = tenantServices.BuildServiceProvider())
        {
            var result = await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token);
            Assert.Equal(HealthStatus.Healthy, result.Status);
        }

        // Central migration folder without table -> unhealthy naming table and commands.
        var centralServices = new ServiceCollection();
        centralServices.AddLogging();
        centralServices.AddSingleton<IDatabaseManager>(databases);
        centralServices.AddSingleton<PackageSqlFiles>();
        new DatabaseNotificationServiceProvider().Register(centralServices);
        await using (var services = centralServices.BuildServiceProvider())
        {
            var result = await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token);
            Assert.Equal(HealthStatus.Unhealthy, result.Status);
            var description = result.Entries["notifications"].Description!;
            Assert.Contains("notifications is missing", description, StringComparison.Ordinal);
            Assert.Contains("dotnet run --project app -- migrations:publish", description, StringComparison.Ordinal);
            Assert.Contains("dotnet run --project app -- migrate", description, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task MultiServerValidatorAcceptsPostgresNotificationStore()
    {
        var workspace = RuntimeProcess.CreateWorkspace("multiserver notif ");
        try
        {
            TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["APP_MULTI_SERVER"] = "true",
                ["APP_KEY"] = "base64:" + Convert.ToBase64String(new byte[32]),
                ["FILESYSTEM_DISK"] = "local",
                ["FILESYSTEM_SHARED"] = "true",
                ["FILESYSTEM_KEY"] = new('a', 64),
                ["CACHE_STORE"] = "database",
                ["DB_CONNECTION"] = "pgsql",
                ["DB_HOST"] = "127.0.0.1",
                ["DB_DATABASE"] = "app",
                ["DB_USERNAME"] = "app",
                ["DB_PASSWORD"] = "secret",
                ["NOTIFICATION_TRANSPORT"] = "log",
            });
            var options = SettingsStore.Load(Path.Combine(workspace.FullName, ".env"));
            var central = new CentralPostgres();
            await using var centralLifetime = central.ConfigureAwait(true);
            var services = central.AddTo(new ServiceCollection());
            services.AddLogging();
            new ConfigurationServiceProvider(options).Register(services);
            new DatabaseServiceProvider().Register(services);
            new PostgresDatabaseServiceProvider().Register(services);
            new DatabaseNotificationServiceProvider().Register(services);
            new NotificationServiceProvider().Register(services);
            await using var provider = services.BuildServiceProvider();
            var store = Assert.IsType<DatabaseNotificationStore>(provider.GetRequiredService<INotificationStore>());
            Assert.False(store.IsSingleServerOnly);
        }
        finally
        {
            workspace.Delete(true);
        }
    }
}

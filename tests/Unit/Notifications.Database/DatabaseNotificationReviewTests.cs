using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications.Database;

public sealed class DatabaseNotificationReviewTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("../other")]
    [InlineData("database/../../escape")]
    [InlineData("/tmp/outside")]
    [InlineData("   ")]
    public async Task PublishRejectsEscapingAbsoluteOrBlankMigrationFolders(string badFolder)
    {
        using var workspace = new TempWorkspace();
        var appRoot = Directory.CreateDirectory(workspace.PathOf("app")).FullName;
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
            new SqliteConnectionOptions("default", ":memory:"));
        await using var dbLifetime = databases.ConfigureAwait(true);

        // Covers both env-configured and code-configured folders through the shared PackageSql publisher.
        var services = new ServiceCollection();
        services.AddSingleton<IDatabaseManager>(databases);
        services.AddSingleton<PackageSqlFiles>();
        new DatabaseNotificationServiceProvider(options => options.MigrationFolder = badFolder).Register(services);
        await using var provider = services.BuildServiceProvider();
        var files = provider.GetRequiredService<PackageSqlFiles>();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            files.PublishAsync(appRoot, Token, DatabaseNotificationServiceProvider.Package));
        Assert.False(Directory.Exists(Path.Combine(workspace.Root, "other")));
    }

    [Theory]
    [InlineData("database/migrations")]
    [InlineData("database/tenant/migrations")]
    public async Task BootFailsForThirdPartyDriverWithoutNotificationsSqlUnlessCustomStoreRegistered(string folder)
    {
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["acme"] = new AcmeDatabaseDriver() },
            new SqliteConnectionOptions("default", ":memory:") { Driver = "acme" });
        await using var dbLifetime = databases.ConfigureAwait(true);

        // Registered DatabaseNotificationStore must fail at startup for both central and tenant folders.
        IServiceProviderModule module = new DatabaseNotificationServiceProvider(options => options.MigrationFolder = folder);
        var services = new ServiceCollection();
        services.AddSingleton<IDatabaseManager>(databases);
        services.AddSingleton<PackageSqlFiles>();
        module.Register(services);
        await using (var provider = services.BuildServiceProvider())
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => module.BootAsync(provider, Token));
            Assert.Contains("Larasharp.Notifications.Database", error.Message, StringComparison.Ordinal);
            Assert.Contains("has no SQL for the database driver 'acme'", error.Message, StringComparison.Ordinal);
        }

        // Application's own INotificationStore must not be refused.
        var customServices = new ServiceCollection();
        customServices.AddSingleton<IDatabaseManager>(databases);
        customServices.AddSingleton<PackageSqlFiles>();
        customServices.AddSingleton<INotificationStore, MemoryNotificationStore>();
        module.Register(customServices);
        await using var customProvider = customServices.BuildServiceProvider();
        await module.BootAsync(customProvider, Token);
    }

    [Fact]
    public async Task ConfigureCallbackUpdatesSettingsStoreAndPreservesConflictingStoreCheck()
    {
        // Unfrozen SettingsStore receives the change so every reader sees the same final value.
        var store = new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal));
        var services = new ServiceCollection();
        services.AddSingleton(store);
        new DatabaseNotificationServiceProvider(options => options.MigrationFolder = "database/tenant/migrations").Register(services);
        await using (var provider = services.BuildServiceProvider())
        {
            Assert.Equal("database/tenant/migrations", store.Get<DatabaseNotificationSettings>().MigrationFolder);
            Assert.Equal("database/tenant/migrations", provider.GetRequiredService<DatabaseNotificationSettings>().MigrationFolder);
        }

        // Conflicting second SettingsStore registered via factory must still throw Conflict.
        var primary = new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal));
        var conflicting = new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal));
        var bad = new ServiceCollection();
        bad.AddSingleton(primary);
        new DatabaseNotificationServiceProvider(options => options.MigrationFolder = "database/tenant/migrations").Register(bad);
        bad.AddSingleton<SettingsStore>(_ => conflicting);
        await using var badProvider = bad.BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(() => badProvider.GetRequiredService<DatabaseNotificationSettings>());
        Assert.Contains("different settings", error.Message, StringComparison.Ordinal);
    }
}

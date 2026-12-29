using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Unit.Events;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class PackageSqlFilesTests
{
    [Fact]
    public void MigrationQueriesUseThePackagePrefix() =>
        Assert.Equal("select 'pgsql'", new Framework.Database.Migrations.MigrationSql(Files[0]).Text("find"));

    private static readonly SqlAssembly Shop = new(
        ("sqlite.find", "select 'sqlite'"), ("sqlite.add", "select 1"), ("sqlite.migrations.1_create_shop", "create table shop (id integer)"),
        ("pgsql.find", "select 'pgsql'"), ("pgsql.add", "select 1"), ("pgsql.sweep", "select 1"),
        ("pgsql.migrations.10_create_last", "select 10"), ("pgsql.migrations.9_create_first", "select 9"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static IReadOnlyList<PackageSql> Files => PackageSql.FindAll("Sample.Shop", Shop, SqlAssembly.Prefix);

    [Fact]
    public void FindsTheFilesOfEachDriver()
    {
        Assert.Equal(["pgsql", "sqlite"], Files.Select(static files => files.Driver));
        Assert.Equal(["find", "add", "sweep"], Files[0].ListQueries());
        Assert.Equal(["create_first", "create_last"], Files[0].ListMigrations().Select(static migration => migration.Name));
    }

    [Fact]
    public void AMigrationWithoutANumberIsRefused()
    {
        var files = new PackageSql("Sample.Shop", "pgsql", new SqlAssembly(("pgsql.migrations.create_shop", "")), SqlAssembly.Prefix);
        var error = Assert.Throws<InvalidOperationException>(() => files.ListMigrations().ToArray());
        Assert.Equal("The embedded migration 'migrations.create_shop' must be named <number>_<name>.sql.", error.Message);
    }

    [Fact]
    public async Task CheckNamesEveryQueryThatAnotherDriverHas()
    {
        var manager = Open();
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, Files);
        await using var filesLifetime = files.ConfigureAwait(true);
        Assert.Equal("Sample.Shop has incomplete SQL for the database driver 'sqlite'. Missing: sweep.",
            Assert.Throws<InvalidDataException>(files.Check).Message);
    }

    [Fact]
    public async Task CheckNamesAPackageWithoutTheDriver()
    {
        var manager = Open();
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, [Files[0]]);
        await using var filesLifetime = files.ConfigureAwait(true);
        const string Expected = "Sample.Shop has no SQL for the database driver 'sqlite'.";
        Assert.Equal(Expected, Assert.Throws<InvalidDataException>(files.Check).Message);
        Assert.Equal(Expected, Assert.Throws<InvalidDataException>(() => files.Central("Sample.Shop")).Message);
        Assert.Equal(Expected, Assert.Throws<InvalidDataException>(() => files.Separate("Sample.Shop", "shop")).Message);
        Assert.Equal(Expected, Assert.Throws<InvalidDataException>(() => files.On("Sample.Shop", manager.CentralConnection())).Message);
        Assert.Equal(Expected, Assert.Throws<InvalidDataException>(() => Files[0].On(manager.CentralConnection())).Message);
    }

    [Fact]
    public async Task APackageThatIsNotRegisteredIsNamed()
    {
        using var workspace = new TempWorkspace();
        var manager = Open();
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, Files);
        await using var filesLifetime = files.ConfigureAwait(true);
        const string Expected = "Sample.Shopp is not registered. Register a PackageSql for it.";
        Assert.Equal(Expected, Assert.Throws<InvalidDataException>(() => files.Central("Sample.Shopp")).Message);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => files.PublishAsync(workspace.Root, Token, "Sample.Shop", "Sample.Shopp"));
        Assert.Equal(Expected, error.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(workspace.Root));
    }

    /// <summary>The application has the package, but selected something else.</summary>
    [Fact]
    public async Task CheckAndPublishIgnoreAPackageThatNobodySelected()
    {
        using var workspace = new TempWorkspace();
        var manager = Open();
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, [Files[0] with { IsRequired = false }]);
        await using var filesLifetime = files.ConfigureAwait(true);
        files.Check();
        Assert.Empty(await files.PublishAsync(workspace.Root, Token));
    }

    [Fact]
    public async Task TheLastRegistrationOfADriverCounts()
    {
        var other = new SqlAssembly(("sqlite.find", "select 'other'"), ("sqlite.add", ""), ("sqlite.sweep", ""));
        var manager = Open();
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, [.. Files, new("Sample.Shop", "SQLite", other, SqlAssembly.Prefix)]);
        await using var filesLifetime = files.ConfigureAwait(true);
        files.Check();
        Assert.Equal("other", await files.Central("Sample.Shop").FirstAsync("find", static row => row.GetString(0), Token));
    }

    [Fact]
    public async Task PublishKeepsTheOrderAndTheFolderOfThePackage()
    {
        using var workspace = new TempWorkspace();
        var manager = Open();
        await using var managerLifetime = manager.ConfigureAwait(true);
        var more = new PackageSql("Sample.More", "sqlite", new SqlAssembly(("sqlite.migrations.2_two", "2"), ("sqlite.migrations.1_one", "1")), SqlAssembly.Prefix)
        {
            MigrationFolder = "database/more",
        };
        var files = new PackageSqlFiles(manager, [.. Files, more]);
        await using var filesLifetime = files.ConfigureAwait(true);

        var only = Assert.Single(await files.PublishAsync(workspace.Root, Token, "Sample.Shop"));
        Assert.Equal("database/migrations/sqlite", only.Folder);
        var published = await files.PublishAsync(workspace.Root, Token);

        Assert.Equal([false, true, true], published.Select(static migration => migration.IsNew));
        Assert.Equal(["1", "2"], Directory.GetFiles(workspace.PathOf("database", "more", "sqlite")).Order(StringComparer.Ordinal).Select(File.ReadAllText));
    }

    [Fact]
    public async Task TheSecondDatabaseIsClosedWithTheFiles()
    {
        using var workspace = new TempWorkspace();
        var manager = Open(workspace.PathOf("app.sqlite"));
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, Files);
        var separate = files.Separate("Sample.Shop", "shop");
        Assert.Equal("sqlite", await separate.FirstAsync("find", static row => row.GetString(0), Token));

        await files.DisposeAsync();
        await files.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => separate.ExecuteAsync("find", Token));
        Assert.Throws<ObjectDisposedException>(() => files.Separate("Sample.Shop", "shop"));
    }

    /// <summary>A file of a package may have its own transaction, and a file that only reads does not wait for a writer.</summary>
    [Fact]
    public async Task ASecondDatabaseRunsAFileAsItIs() => await WithLockedSecondDatabaseAsync(async files =>
    {
        var separate = files.Separate("Sample.Shop", "shop");
        Assert.Equal([0L], await separate.ListAsync("count", static row => row.GetInt64(0), Token).ConfigureAwait(true));
    }, static files => files.Separate("Sample.Shop", "shop").ExecuteAsync("add", Token)).ConfigureAwait(true);

    [Fact]
    public async Task TheLimitOfAStatementCountsForTheWaitForItsTurn() => await WithLockedSecondDatabaseAsync(async files =>
    {
        var write = files.SeparateAccess("Sample.Shop", "shop").Write.WithLimit(TimeSpan.FromMilliseconds(200));
        var added = write.ExecuteAsync("insert", Token);
        await Assert.ThrowsAsync<SqliteException>(() => added.WaitAsync(TimeSpan.FromSeconds(10), Token)).ConfigureAwait(true);
    }, static files => files.SeparateAccess("Sample.Shop", "shop").Write.ExecuteAsync("insert", Token)).ConfigureAwait(true);

    private static async Task WithLockedSecondDatabaseAsync(Func<PackageSqlFiles, Task> whileLocked, Func<PackageSqlFiles, Task> afterwards)
    {
        using var workspace = new TempWorkspace();
        var manager = Open(workspace.PathOf("app.sqlite"));
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, [new PackageSql("Sample.Shop", "sqlite", new SqlAssembly(
            ("sqlite.create", "create table shop (id integer)"), ("sqlite.insert", "insert into shop values (1)"),
            ("sqlite.add", "begin immediate; insert into shop values (1); commit;"), ("sqlite.count", "select count(*) from shop")), SqlAssembly.Prefix)]);
        await using var filesLifetime = files.ConfigureAwait(true);
        var separate = files.Separate("Sample.Shop", "shop");
        await separate.ExecuteAsync("create", Token).ConfigureAwait(true);
        using (var holder = new SqliteConnection($"Data Source={workspace.PathOf("app.shop.sqlite")};Pooling=False"))
        {
            await holder.OpenAsync(Token).ConfigureAwait(true);
            using var transaction = await holder.BeginTransactionAsync(Token).ConfigureAwait(true);
            await whileLocked(files).ConfigureAwait(true);
        }
        await afterwards(files).ConfigureAwait(true);
        Assert.Equal([1L], await separate.ListAsync("count", static row => row.GetInt64(0), Token).ConfigureAwait(true));
    }

    /// <summary>The processes of one application start together, and none of them ran 'migrate' for the second file.</summary>
    [Fact]
    public async Task ProcessesThatStartTogetherCreateOneSecondDatabase()
    {
        var shop = new PackageSql("Sample.Shop", "sqlite", new SqlAssembly(
            ("sqlite.create", "create table if not exists shop (id integer)"), ("sqlite.add", "insert into shop values (1)"), ("sqlite.list", "select id from shop")), SqlAssembly.Prefix);
        for (var round = 0; round < 10; round++)
        {
            using var workspace = new TempWorkspace();
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                var manager = Open(workspace.PathOf("app.sqlite"));
                await using var managerLifetime = manager.ConfigureAwait(false);
                var files = new PackageSqlFiles(manager, [shop]);
                await using var filesLifetime = files.ConfigureAwait(false);
                var separate = files.Separate("Sample.Shop", "shop");
                await separate.ExecuteAsync("create", Token).ConfigureAwait(false);
                await separate.ExecuteAsync("add", Token).ConfigureAwait(false);
            }, Token))).ConfigureAwait(true);

            var reader = Open(workspace.PathOf("app.shop.sqlite"));
            await using var readerLifetime = reader.ConfigureAwait(true);
            Assert.Equal(8, (await shop.On(reader.CentralConnection()).ListAsync("list", static row => row.GetInt64(0), Token).ConfigureAwait(true)).Count);
            Assert.False(File.Exists(workspace.PathOf("app.sqlite")));
        }
    }

    [Fact]
    public async Task APackageDoesNotMoveTheReadsOfTheApplicationToTheWriteServer()
    {
        var writer = new FakeDbDataSource("writer");
        await using var writerLifetime = writer.ConfigureAwait(true);
        var reader = new FakeDbDataSource("reader");
        await using var readerLifetime = reader.ConfigureAwait(true);
        var manager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal)
            {
                ["fake"] = new FakeDbDataSource.FakeDriver((_, useReadReplica) => useReadReplica ? reader : writer),
            },
            new FakeConnectionOptions("default", HasReader: true));
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, [new("Sample.Shop", "fake", new SqlAssembly(("fake.add", "add")), SqlAssembly.Prefix)]);
        await using var filesLifetime = files.ConfigureAwait(true);

        await files.Central("Sample.Shop").ExecuteAsync("add", Token);
        await manager.CentralConnection().ScalarAsync<object>(SqlQuery.Raw("read"), Token);

        Assert.Equal(["add"], writer.ExecutedSql);
        Assert.Equal(["read"], reader.ExecutedSql);
    }

    [Fact]
    public async Task ACancelledStatementOpensNoConnection()
    {
        var source = new FakeDbDataSource("writer");
        await using var sourceLifetime = source.ConfigureAwait(true);
        var connection = new DatabaseConnection("default", new FakeDbDataSource.FakeDriver((_, _) => source), source);
        await using var connectionLifetime = connection.ConfigureAwait(true);
        var sql = new PackageSql("Sample.Shop", "fake", new SqlAssembly(("fake.add", "add")), SqlAssembly.Prefix).On(connection);

        await Assert.ThrowsAsync<OperationCanceledException>(() => sql.ExecuteAsync("add", new CancellationToken(canceled: true)));
        Assert.Equal(0, source.CreatedConnections);
    }

    [Fact]
    public async Task AnApplicationOnSqliteStartsWithThePostgresPackagesInstalled()
    {
        var manager = Open();
        await using var managerLifetime = manager.ConfigureAwait(true);
        var services = new ServiceCollection();
        new BootstrapServiceProvider(EventDeferralTests.LocalOptions("QUEUE_CONNECTION=sync")).Register(services);
        new Larasharp.Framework.Queue.DatabaseQueueServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        var registered = provider.GetServices<PackageSql>().ToArray();
        Assert.Contains(registered, static files => files.Package == "Larasharp.Queue.Database");
        var files = new PackageSqlFiles(manager, registered);
        await using var filesLifetime = files.ConfigureAwait(true);
        files.Check();
    }

    [Theory]
    [InlineData("sync", false)]
    [InlineData("database", true)]
    public async Task OnlyTheSelectedQueueRequiresSqlForAnUnknownDialect(string connection, bool required)
    {
        var services = new ServiceCollection();
        var environment = SqliteBootstrapAndVerifierTests.BaseSqliteEnv();
        environment["QUEUE_CONNECTION"] = connection;
        services.AddSingleton(Larasharp.Framework.Configuration.SettingsStore.FromEnvironment(environment));
        new Larasharp.Framework.Queue.DatabaseQueueServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal),
            new FakeConnectionOptions("default", Driver: "acme"));
        await using var lifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, provider.GetServices<PackageSql>());
        await using var sqlLifetime = files.ConfigureAwait(true);
        if (required)
        {
            var error = Assert.Throws<InvalidDataException>(files.Check);
            Assert.Contains("Larasharp.Queue.Database", error.Message, StringComparison.Ordinal);
            Assert.Contains("acme", error.Message, StringComparison.Ordinal);
        }
        else
            files.Check();
    }

    private static DatabaseManager Open(string file = ":memory:") => new(
        new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
        new SqliteConnectionOptions("default", file));
}

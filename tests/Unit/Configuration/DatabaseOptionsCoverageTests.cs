using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class DatabaseOptionsCoverageTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void DatabaseOptionsIsConfiguredAndCheckCoverUnsetUnknownAndProductionPaths()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new AppOptions(Name: "App", Environment: "local"));
        using var local = services.BuildServiceProvider();

        Assert.False(new DatabaseOptions().IsConfigured(local));
        Assert.True(new DatabaseOptions("unknown").IsConfigured(local));
        new DatabaseOptions().Check(local);

        var unknownError = Assert.Throws<InvalidDataException>(() => new DatabaseOptions("mysql").Check(local));
        Assert.Equal("DB_CONNECTION names a driver that no installed package registers.", unknownError.Message);

        var prodServices = new ServiceCollection();
        prodServices.AddSingleton(new AppOptions(Name: "App", Environment: "production"));
        using var prod = prodServices.BuildServiceProvider();
        var missingError = Assert.Throws<InvalidDataException>(() => new DatabaseOptions().Check(prod));
        Assert.Equal("DB_CONNECTION is required.", missingError.Message);
    }

    [Fact]
    public async Task DatabaseOptionsUsesExplicitBasePathWhenCreatingManager()
    {
        var root = Directory.CreateTempSubdirectory("larasharp-db-basepath-").FullName;
        try
        {
            var options = ApplicationOptions.FromEnvironment(DatabaseSettingsTests.BaseEnv(
                ("DB_CONNECTION", "sqlite"),
                ("DB_DATABASE", "custom.sqlite")));
            var services = new ServiceCollection();
            new ConfigurationServiceProvider(options).Register(services);
            new DatabaseServiceProvider().Register(services);
            new SqliteDatabaseServiceProvider().Register(services);
            services.AddSingleton(new DatabaseOptions("sqlite") { BasePath = root });
            await using var provider = services.BuildServiceProvider();

            var manager = provider.GetRequiredService<IDatabaseManager>();
            var sqlite = Assert.IsType<SqliteConnectionOptions>(manager.CentralOptions);
            Assert.Equal(root, sqlite.BasePath);

            var storeServices = new ServiceCollection();
            storeServices.AddSingleton(new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal), root));
            await using var storeProvider = storeServices.BuildServiceProvider();
            Assert.Equal(root, new DatabaseOptions().ResolveRoot(storeProvider));

            var bootServices = new ServiceCollection();
            bootServices.AddSingleton(new DatabaseOptions());
            bootServices.AddSingleton(new PackageSql("test", "sqlite", typeof(DatabaseOptionsCoverageTests).Assembly, "Missing.Prefix") { IsRequired = true });
            await using var bootProvider = bootServices.BuildServiceProvider();
            await new DatabaseServiceProvider().BootAsync(bootProvider, Token);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DatabaseDriverDefaultsUseApplicationOptionsStoreAndFailWithoutStore()
    {
        IDatabaseDriver driver = new MinimalDriver();
        using var empty = new ServiceCollection().BuildServiceProvider();
        Assert.True(driver.IsConfigured(empty));
        var noStore = Assert.Throws<InvalidOperationException>(() => driver.ReadCentralSettings(empty, "default", "/tmp"));
        Assert.Contains("No settings store is registered.", noStore.Message, StringComparison.Ordinal);

        var withApp = new ServiceCollection();
        withApp.AddSingleton(ApplicationOptions.FromEnvironment(DatabaseSettingsTests.BaseEnv(("MINIMAL_DB", "ok"))));
        using var provider = withApp.BuildServiceProvider();
        Assert.True(driver.IsConfigured(provider));
        Assert.Equal("default", driver.ReadCentralSettings(provider, "default", "/tmp").Name);
    }

    [Fact]
    public async Task DatabaseHealthCheckReportsSqlStateGenericFailureAndRethrowsUncoveredCancel()
    {
        var driver = new MinimalDriver { Failure = new FakeDbException("28P01") };
        var services = new ServiceCollection();
        services.AddSingleton(new AppOptions(Name: "App", Environment: "production"));
        services.AddSingleton(new DatabaseOptions("minimal"));
        services.AddKeyedSingleton<IDatabaseDriver>("minimal", driver);
        services.AddSingleton<IDatabaseManager>(sp => new DatabaseManager(sp, new MinimalConnectionOptions("default", "v")));
        await using var provider = services.BuildServiceProvider();

        var check = new DatabaseHealthCheck(provider);
        var dbResult = await check.CheckHealthAsync(new HealthCheckContext(), Token);
        Assert.Equal(HealthStatus.Unhealthy, dbResult.Status);
        Assert.Contains("28P01", dbResult.Description, StringComparison.Ordinal);

        driver.Failure = new InvalidOperationException("boom");
        var genericResult = await check.CheckHealthAsync(new HealthCheckContext(), Token);
        Assert.Equal(HealthStatus.Unhealthy, genericResult.Status);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        driver.Failure = new OperationCanceledException(cts.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => check.CheckHealthAsync(new HealthCheckContext(), cts.Token));
    }

    [Fact]
    public void PostgresSettingsSkipsCheckWhenUnselectedAndBuildsReadConnectionString()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new DatabaseOptions("sqlite"));
        using var provider = services.BuildServiceProvider();
        new PostgresSettings { Port = -1 }.Check(provider);

        Assert.False(PostgresConnectionString.TryParseSslMode(null, out _));
        Assert.False(PostgresConnectionString.TryParseSslMode("  ", out _));

        var options = new PostgresConnectionOptions("default", "primary", 5432, "app", "app", new Secret("secret"))
        {
            ConnectionString = "Host=write-explicit",
            ReadConnectionString = "Host=read-explicit",
        };
        Assert.Equal("Host=write-explicit", PostgresConnectionString.Build(options, readOnly: false));
        Assert.Equal("Host=read-explicit", PostgresConnectionString.Build(options, readOnly: true));
    }

    private sealed class MinimalDriver : IDatabaseDriver
    {
        public Exception? Failure { get; set; }
        public string Name => "minimal";
        public IDatabaseMigrationDialect Migrations => throw new NotSupportedException();
        public bool FailedStatementAbortsTransaction => false;
        public DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath) =>
            new MinimalConnectionOptions(connection, env.String("MINIMAL_DB", "default"));
        public StoreReach ReachOf(DatabaseConnectionOptions options) => StoreReach.Process;
        public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) => new FailingDataSource(this);
        public string FormatParameter(int index) => $"@p{index}";
        public void BindParameter(DbParameter parameter, int index, object? value) => parameter.Value = value;
        public string QuoteIdentifier(string identifier) => identifier;
        public bool IsTransientFailure(Exception exception) => false;
        public Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task ApplySessionContextAsync(DbConnection connection, DbTransaction transaction, DatabaseSessionContext? context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<DatabaseSessionContext?> ReadSessionContextAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken = default) => Task.FromResult<DatabaseSessionContext?>(null);
    }

    private sealed record MinimalConnectionOptions(string Name, string Value) : DatabaseConnectionOptions(Name, "minimal");

    private sealed class FailingDataSource(MinimalDriver driver) : DbDataSource
    {
        public override string ConnectionString => "minimal";
        protected override DbConnection CreateDbConnection() => throw driver.Failure ?? new InvalidOperationException("no failure configured");
    }

    [SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Test double.")]
    private sealed class FakeDbException(string sqlState) : DbException("refused")
    {
        public override string? SqlState => sqlState;
    }
}

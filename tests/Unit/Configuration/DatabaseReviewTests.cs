using Larasharp.App.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Regression tests for database settings isolation, masking, validation, and unconfigured startup.</summary>
public sealed class DatabaseReviewTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("acme", true)]
    [InlineData("acme", false)]
    [InlineData("sqlite", true)]
    [InlineData("sqlite", false)]
    public async Task WinningDefaultDriverPreventsPostgresFromReadingOrRegisteringDataSource(string winner, bool postgresFirst)
    {
        var env = winner == "acme"
            ? DatabaseSettingsTests.BaseEnv(("DB_PORT", "bad"), ("DB_PASSWORD", "secret"), ("ACME_FILE", ":memory:"))
            : DatabaseSettingsTests.BaseEnv(("DB_PORT", "bad"), ("DB_PASSWORD", "secret"), ("DB_DATABASE", ":memory:"));
        var services = new ServiceCollection();
        services.AddLogging();
        var config = new ConfigurationServiceProvider(ApplicationOptions.FromEnvironment(env));
        config.Register(services);
        new DatabaseServiceProvider().Register(services);
        if (postgresFirst)
            new PostgresDatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
        services.AddSingleton(new DefaultDatabaseDriver(winner));
        if (winner == "acme")
            new AcmeDatabaseServiceProvider(canStart: true).Register(services);
        if (!postgresFirst)
            new PostgresDatabaseServiceProvider().Register(services);
        ProviderRegistry.FinishRegistration(services);

        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        await config.BootAsync(provider, Token);

        Assert.Equal(winner, provider.GetRequiredService<IDatabaseManager>().CentralOptions.Driver);
        Assert.False(provider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(NpgsqlDataSource)));
        Assert.Empty(provider.GetServices<NpgsqlDataSource>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<NpgsqlDataSource>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task MissingOrBlankPostgresPortIsRequiredInCheckAndConnection(string? port)
    {
        var env = DatabaseSettingsTests.BaseEnv(
            ("DB_HOST", "primary"),
            ("DB_DATABASE", "app"),
            ("DB_USERNAME", "app"),
            ("DB_PASSWORD", "secret"));
        if (port is not null)
            env["DB_PORT"] = port;

        var options = ApplicationOptions.FromEnvironment(env);
        var checkError = await Assert.ThrowsAsync<InvalidDataException>(() => DatabaseSettingsTests.StartAsync(options));
        Assert.Equal("DB_PORT is required.", checkError.Message);

        var connError = Assert.Throws<InvalidDataException>(() => options.Settings.Get<PostgresSettings>().ToConnectionOptions());
        Assert.Equal("DB_PORT is required.", connError.Message);
    }

    [Fact]
    public async Task AboutRefusesSampleEnvWithConfiguredDatabaseWithoutConnecting()
    {
        using var workspace = new TempWorkspace();
        var example = await File.ReadAllTextAsync(Path.Combine(ProjectRoot(), ".env.example"), Token);
        example = example
            .Replace("DB_PASSWORD=change-me", "DB_PASSWORD=real-sample-password", StringComparison.Ordinal)
            .Replace("CACHE_STORE=array", "CACHE_STORE=database", StringComparison.Ordinal)
            .Replace("MAINTENANCE_DRIVER=file", "MAINTENANCE_DRIVER=cache", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, ".env.example"), example, Token);

        var (code, _, err) = await RunConsoleAsync(workspace.Root, ["about"]);
        Assert.NotEqual(0, code);
        Assert.Contains("APP_ENV", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectionStringInDbConnectionIsMaskedInConfigShowAndMakeMigration()
    {
        var (show, mig) = await RunTwoConsoleCommandsAsync(
            "\nDB_CONNECTION=Host=example;Username=alice;Password=leaktest\n",
            ["config:show", "database"],
            ["make:migration", "create_widgets"]);
        Assert.Equal(0, show.Code);
        Assert.Contains("DB_CONNECTION=***", show.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("leaktest", show.Out, StringComparison.Ordinal);
        Assert.NotEqual(0, mig.Code);
        Assert.DoesNotContain("leaktest", mig.Out + mig.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidPostgresSslModeFailsWithoutLeakingValue()
    {
        var env = DatabaseSettingsTests.BaseEnv(
            ("DB_HOST", "primary"),
            ("DB_PORT", "5432"),
            ("DB_DATABASE", "app"),
            ("DB_USERNAME", "app"),
            ("DB_PASSWORD", "secret"),
            ("DB_SSLMODE", "Password=leaktest"));
        var options = ApplicationOptions.FromEnvironment(env);

        var checkError = await Assert.ThrowsAsync<InvalidDataException>(() => DatabaseSettingsTests.StartAsync(options));
        Assert.Contains("DB_SSLMODE", checkError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("leaktest", checkError.Message, StringComparison.Ordinal);

        var connError = Assert.Throws<InvalidDataException>(() => options.Settings.Get<PostgresSettings>().ToConnectionOptions());
        Assert.Contains("DB_SSLMODE", connError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("leaktest", connError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateEnvSharesSecretKeysWithSettingsStoreInBothOrders()
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal) { ["ACME_VALUE"] = "top-secret-value" };
        var firstStore = new SettingsStore(raw);
        _ = firstStore.CreateEnv().Secret("ACME_VALUE");
        _ = firstStore.Get<PlainAcmeSettings>();
        Assert.Equal("***", firstStore.Display("acme")!["ACME_VALUE"]);

        var secondStore = new SettingsStore(raw);
        _ = secondStore.Get<PlainAcmeSettings>();
        _ = secondStore.CreateEnv().Secret("ACME_VALUE");
        Assert.Equal("***", secondStore.Display("acme")!["ACME_VALUE"]);
    }

    [Fact]
    public async Task ProductionCheckValidatesThirdPartyDriverWithoutIsConfiguredOverride()
    {
        var env = DatabaseSettingsTests.BaseEnv(("APP_ENV", "production"), ("DB_CONNECTION", "acme"));
        var options = ApplicationOptions.FromEnvironment(env);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => DatabaseSettingsTests.StartAsync(options, includeAcme: true));
        Assert.Contains("ACME_FILE", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("pgsql")]
    public async Task MakeMigrationAndMigrationsPublishIgnoreInvalidDbPort(string driver)
    {
        var (mig, pub) = await RunTwoConsoleCommandsAsync(
            $"\nDB_CONNECTION={driver}\nDB_PORT=bad\n",
            ["make:migration", "create_notes"],
            ["migrations:publish"]);
        Assert.Equal(0, mig.Code);
        Assert.Contains("create_notes.sql", mig.Out, StringComparison.Ordinal);
        Assert.Equal("", mig.Err);
        Assert.Equal(0, pub.Code);
        Assert.Equal("", pub.Err);
    }

    [Theory]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public async Task ZeroDbTimeoutIsRefusedForBothDrivers(string driver)
    {
        var env = driver == "pgsql"
            ? DatabaseSettingsTests.BaseEnv(("DB_CONNECTION", "pgsql"), ("DB_HOST", "primary"), ("DB_PORT", "5432"), ("DB_DATABASE", "app"), ("DB_USERNAME", "app"), ("DB_PASSWORD", "secret"), ("DB_TIMEOUT", "0"))
            : DatabaseSettingsTests.BaseEnv(("DB_CONNECTION", "sqlite"), ("DB_DATABASE", ":memory:"), ("DB_TIMEOUT", "0"));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => DatabaseSettingsTests.StartAsync(ApplicationOptions.FromEnvironment(env)));
        Assert.Equal("DB_TIMEOUT must be a number from 1 to 3600.", error.Message);
    }

    [Fact]
    public async Task UnconfiguredDatabaseAppStartsAndPicksMemoryStores()
    {
        using var fixture = new Fixture();
        var app = Application.Configure().CreateWeb([], root: fixture.Root);
        await using var lifetime = app.ConfigureAwait(false);
        await app.StartAsync(Token);

        var atomics = app.Services.GetRequiredService<IAtomicStore>();
        Assert.IsType<CacheAtomicStore>(atomics);
        Assert.Equal(StoreReach.Process, atomics.Reach);
        Assert.IsType<ArrayCache>(app.Services.GetRequiredKeyedService<ICacheDriver>("array"));
        var queue = app.Services.GetRequiredService<QueueManager>();
        Assert.IsType<NullFailedJobStore>(queue.Failed);
        Assert.Null(queue.Batches);
        var health = await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token);
        Assert.Equal(HealthStatus.Healthy, health.Entries["database"].Status);

        await app.StopAsync(Token);
    }

    private static async Task<((int Code, string Out, string Err) First, (int Code, string Out, string Err) Second)> RunTwoConsoleCommandsAsync(
        string appendEnv, string[] first, string[] second)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, appendEnv, Token).ConfigureAwait(false);
        return (await RunConsoleAsync(fixture.Root, first).ConfigureAwait(false),
            await RunConsoleAsync(fixture.Root, second).ConfigureAwait(false));
    }

    private static async Task<(int Code, string Out, string Err)> RunConsoleAsync(string root, string[] args)
    {
        var kernel = Application.Configure().CreateConsole(root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await kernel.RunAsync(args, output, error, input: null, Token).ConfigureAwait(false);
        return (code, output.ToString(), error.ToString());
    }

    private static string ProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, ".env.example")))
            dir = dir.Parent;
        return dir!.FullName;
    }

    private sealed record PlainAcmeSettings(string Value) : ISettings<PlainAcmeSettings>
    {
        public static string Section => "acme";
        public static PlainAcmeSettings Read(Env env) => new(env.String("ACME_VALUE", ""));
        public void Check(IServiceProvider services) { }
    }
}

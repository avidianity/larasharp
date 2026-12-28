using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Verifies central NpgsqlDataSource registration matrix and sample-file safety across driver selection modes.</summary>
public sealed class DatabaseSampleAndDataSourceTests
{
    public static TheoryData<string, int, int, int> RegistrationOrders => new()
    {
        { "sqlite", 0, 1, 2 },
        { "sqlite", 0, 2, 1 },
        { "sqlite", 1, 0, 2 },
        { "sqlite", 1, 2, 0 },
        { "sqlite", 2, 0, 1 },
        { "sqlite", 2, 1, 0 },
        { "acme", 0, 1, 2 },
        { "acme", 2, 0, 1 },
    };

    [Theory]
    [MemberData(nameof(RegistrationOrders))]
    public async Task UnselectedPostgresNeverBlocksApplicationDataSourceInAnyOrder(string winner, int pgPos, int winPos, int appPos)
    {
        var env = winner == "acme"
            ? DatabaseSettingsTests.BaseEnv(("DB_PORT", "bad"), ("DB_PASSWORD", "secret"), ("ACME_FILE", ":memory:"))
            : DatabaseSettingsTests.BaseEnv(("DB_PORT", "bad"), ("DB_PASSWORD", "secret"), ("DB_DATABASE", ":memory:"));
        env["DB_CONNECTION"] = winner;
        var services = new ServiceCollection();
        services.AddLogging();
        var config = new ConfigurationServiceProvider(ApplicationOptions.FromEnvironment(env));
        config.Register(services);
        new DatabaseServiceProvider().Register(services);

        var actions = new (int Order, Action Run)[]
        {
            (pgPos, () => new PostgresDatabaseServiceProvider().Register(services)),
            (winPos, () =>
            {
                new SqliteDatabaseServiceProvider().Register(services);
                if (winner == "acme")
                    new AcmeDatabaseServiceProvider(canStart: true).Register(services);
            }),
            (appPos, () => services.AddNpgsqlDataSource("Host=reports")),
        };
        foreach (var step in actions.OrderBy(static item => item.Order))
            step.Run();

        await using var provider = services.BuildServiceProvider();
        await config.BootAsync(provider, TestContext.Current.CancellationToken);
        AssertSingleDataSource(provider, "Host=reports", exact: true);
    }

    [Theory]
    [InlineData("env", false)]
    [InlineData("env", true)]
    [InlineData("code", false)]
    [InlineData("code", true)]
    [InlineData("default", false)]
    [InlineData("default", true)]
    public async Task SelectedPostgresOffersCentralDataSourceForEnvCodeAndDefault(string mode, bool appBefore)
    {
        var env = DatabaseSettingsTests.BaseEnv(
            ("DB_HOST", "primary"),
            ("DB_PORT", "5432"),
            ("DB_DATABASE", "app"),
            ("DB_USERNAME", "app"),
            ("DB_PASSWORD", "secret"));
        if (mode == "env")
            env["DB_CONNECTION"] = "pgsql";
        var options = ApplicationOptions.FromEnvironment(env);
        if (mode == "code")
            options = options.Configure(config => config.Settings.Change<DatabaseOptions>((db, _) => db with { Driver = "pgsql" }));

        var services = new ServiceCollection();
        services.AddLogging();
        new ConfigurationServiceProvider(options).Register(services);
        new DatabaseServiceProvider().Register(services);
        if (mode == "code")
            services.AddSingleton(new DefaultDatabaseDriver("sqlite"));
        if (appBefore)
            services.AddNpgsqlDataSource("Host=reports");
        new PostgresDatabaseServiceProvider().Register(services);
        if (!appBefore)
            services.AddNpgsqlDataSource("Host=reports");

        await using var provider = services.BuildServiceProvider();
        AssertSingleDataSource(provider, "Host=primary", exact: false);
    }

    [Fact]
    public async Task ADefaultDriverThatChangesTooLateGivesAClearError()
    {
        var services = CreateSelected(DatabaseSettingsTests.BaseEnv(("DB_HOST", "primary"), ("DB_DATABASE", ":memory:"), ("DB_USERNAME", "app"), ("DB_PASSWORD", "secret")));
        new SqliteDatabaseServiceProvider().Register(services);
        services.AddSingleton(new DefaultDatabaseDriver("sqlite"));
        await using var provider = services.BuildServiceProvider();

        var error = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<NpgsqlDataSource>);
        Assert.Contains("Select the driver with DB_CONNECTION.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADataSourceThatTheApplicationReplacesAfterwardsWins()
    {
        var services = CreateSelected(DatabaseSettingsTests.BaseEnv(
            ("DB_CONNECTION", "pgsql"), ("DB_HOST", "primary"), ("DB_DATABASE", "app"), ("DB_USERNAME", "app"), ("DB_PASSWORD", "secret")));
        await using var reports = NpgsqlDataSource.Create("Host=reports");
        services.Replace(ServiceDescriptor.Singleton(reports));
        new PostgresDatabaseServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();

        AssertSingleDataSource(provider, "Host=reports", exact: true);
    }

    private static ServiceCollection CreateSelected(Dictionary<string, string> env)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new ConfigurationServiceProvider(ApplicationOptions.FromEnvironment(env)).Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        return services;
    }

    [Theory]
    [InlineData("sqlite", false)]
    [InlineData("sqlite", true)]
    [InlineData("pgsql", false)]
    [InlineData("pgsql", true)]
    [InlineData("acme", false)]
    [InlineData("acme", true)]
    public async Task SampleCheckUsesFinalDriverFromCodeOrEnvWithoutCreatingFilesOrConnections(string driver, bool inCode)
    {
        var token = TestContext.Current.CancellationToken;
        using var workspace = new TempWorkspace();
        var sqliteFile = Path.Combine(workspace.Root, "accounts.sqlite");
        var acmeFile = Path.Combine(workspace.Root, "sample.acme");
        var sample = await File.ReadAllTextAsync(Path.Combine(FindProjectRoot(), ".env.example"), token);
        sample = sample
            .Replace("DB_DATABASE=larasharp", $"DB_DATABASE={sqliteFile}", StringComparison.Ordinal)
            .Replace("DB_PASSWORD=change-me", driver == "pgsql" ? "DB_PASSWORD=real-sample-password" : "DB_PASSWORD=change-me", StringComparison.Ordinal)
            .Replace("CACHE_STORE=array", "CACHE_STORE=database", StringComparison.Ordinal)
            .Replace("MAINTENANCE_DRIVER=file", "MAINTENANCE_DRIVER=cache", StringComparison.Ordinal)
            + $"\nACME_FILE={acmeFile}\n"
            + (inCode ? "" : $"DB_CONNECTION={driver}\n");
        await File.WriteAllTextAsync(Path.Combine(workspace.Root, ".env.example"), sample, token);

        var options = ApplicationOptions.LoadLocalDefaults(workspace.Root);
        if (inCode)
            options = options.Configure(config => config.Settings.Change<DatabaseOptions>((db, _) => db with { Driver = driver }));

        var services = new ServiceCollection();
        services.AddLogging();
        var config = new ConfigurationServiceProvider(options);
        config.Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
        new AcmeDatabaseServiceProvider(canStart: true).Register(services);

        await using var provider = services.BuildServiceProvider();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => config.BootAsync(provider, token));
        Assert.Equal("APP_ENV", error.Message);
        Assert.False(File.Exists(sqliteFile));
        Assert.False(File.Exists(Path.Combine(workspace.Root, "accounts.cache.sqlite")));
        Assert.False(File.Exists(acmeFile));
    }

    private static void AssertSingleDataSource(IServiceProvider provider, string expected, bool exact)
    {
        Assert.True(provider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(NpgsqlDataSource)));
        var source = Assert.Single(provider.GetServices<NpgsqlDataSource>());
        if (exact)
            Assert.Equal(expected, source.ConnectionString);
        else
            Assert.Contains(expected, source.ConnectionString, StringComparison.Ordinal);
        Assert.Same(source, provider.GetRequiredService<NpgsqlDataSource>());
    }

    private static string FindProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, ".env.example")))
            dir = dir.Parent;
        return dir!.FullName;
    }
}

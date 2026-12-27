using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Routing;
using Larasharp.Tests.Support.Http;
using Npgsql;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

public sealed class DatabaseStartupFailureTests
{
    private static string? Admin => Environment.GetEnvironmentVariable("TEST_DATABASE_URL");
    public static bool Configured => !string.IsNullOrEmpty(Admin);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Trait("Category", "Integration")]
    [Theory(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    [InlineData("password", "The server refused the login (28P01). Check DB_USERNAME and DB_PASSWORD.")]
    [InlineData("database", "The database does not exist (3D000). Check DB_DATABASE.")]
    [InlineData("port", "The server does not answer. Check that it runs, and check DB_HOST and DB_PORT.")]
    public async Task TheHealthCheckNamesTheBrokenSetting(string broken, string expected)
    {
        var settings = new NpgsqlConnectionStringBuilder(Admin!);
        if (broken == "password")
            settings.Password = "wrong-secret";
        if (broken == "database")
            settings.Database = "missing_db";
        if (broken == "port")
            settings.Port = FreePort();

        var entry = await CheckAsync(settings).ConfigureAwait(true);

        Assert.Equal(HealthStatus.Unhealthy, entry.Status);
        Assert.Equal(expected, entry.Description);
        Assert.IsAssignableFrom<NpgsqlException>(entry.Exception);
    }

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public async Task TheTextOfTheServerStaysInTheLog()
    {
        var settings = new NpgsqlConnectionStringBuilder(Admin!) { Database = $"refuses_{Guid.NewGuid():N}", Pooling = false };
        await RunAsync(Admin!, $"create database {settings.Database}").ConfigureAwait(true);
        try
        {
            await RunAsync(settings.ConnectionString, """
                create function refuse() returns event_trigger language plpgsql as $$
                begin
                    raise exception 'login % is not allowed here', session_user;
                end $$;
                create event trigger refuse on login execute function refuse();
                alter event trigger refuse enable always
                """).ConfigureAwait(true);

            var entry = await CheckAsync(settings).ConfigureAwait(true);

            Assert.Equal("The server refused the connection (P0001). The log has the details.", entry.Description);
            Assert.Contains("is not allowed here", entry.Exception!.Message, StringComparison.Ordinal);
        }
        finally
        {
            await RunAsync(Admin!, $"drop database {settings.Database} with (force)").ConfigureAwait(true);
        }
    }

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(1)]
    [InlineData(5000)]
    public async Task AServerThatStaysSilentDoesNotAnswer(int limitInMilliseconds)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var settings = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            Database = "app",
            Username = "app",
            Password = "secret",
        };

        // The short limit ends while the connection opens. With the long one the driver connects, goes on after the limit, and gives up by itself.
        var entry = await CheckAsync(settings, TimeSpan.FromMilliseconds(limitInMilliseconds)).ConfigureAwait(true);

        Assert.Equal("The server does not answer. Check that it runs, and check DB_HOST and DB_PORT.", entry.Description);
    }

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Requires PostgreSQL")]
    public async Task CanceledProbeDoesNotReportAnOutage()
    {
        var result = await CheckAsync(new NpgsqlConnectionStringBuilder(Admin!), cancel: true);
        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    private static async Task<HealthReportEntry> CheckAsync(NpgsqlConnectionStringBuilder settings, TimeSpan? limit = null, bool cancel = false)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName,
            $"\nCACHE_STORE=database\nDB_MAX_POOL_SIZE=4\nDB_HOST={settings.Host}\nDB_PORT={settings.Port}\nDB_DATABASE={settings.Database}\nDB_USERNAME={settings.Username}\nDB_PASSWORD={settings.Password}\n",
            Token).ConfigureAwait(true);
        var services = new ServiceCollection();
        using var log = new LogCapture();
        services.AddLogging(builder => builder.AddProvider(log));
        new ConfigurationServiceProvider(ApplicationOptions.Load(fixture.PathName)).Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        new Larasharp.Framework.Cache.DatabaseCacheServiceProvider().Register(services);
        ProviderRegistry.FinishRegistration(services);
        if (limit is { } time)
            services.PostConfigure<HealthCheckServiceOptions>(options => options.Registrations.Single(static check => check.Name == "database").Timeout = time);
        var provider = services.BuildServiceProvider();
        await using var providerLifetime = provider.ConfigureAwait(true);
        var checks = provider.GetRequiredService<HealthCheckService>();
        if (cancel)
        {
            var source = provider.GetRequiredService<NpgsqlDataSource>();
            using var first = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
            using var second = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
            using var third = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
            using var fourth = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
            using var caller = new CancellationTokenSource(700);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ReadinessCheck.CheckAsync(checks, new HttpOptions(), caller.Token)).ConfigureAwait(true);
            Assert.Empty(log.Errors);
        }
        return (await checks.CheckHealthAsync(Token).ConfigureAwait(true)).Entries["database"];
    }

    private static async Task RunAsync(string address, string sql)
    {
        var connection = new NpgsqlConnection(address);
        await using var lifetime = connection.ConfigureAwait(true);
        await connection.OpenAsync(Token).ConfigureAwait(true);
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The text is written in this file.
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

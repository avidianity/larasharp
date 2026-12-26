using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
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
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName,
            $"\nCACHE_STORE=database\nDB_HOST={settings.Host}\nDB_PORT={settings.Port}\nDB_DATABASE={settings.Database}\nDB_USERNAME={settings.Username}\nDB_PASSWORD={settings.Password}\n",
            Token).ConfigureAwait(true);
        var services = new ServiceCollection();
        services.AddLogging();
        new DatabaseServiceProvider(ApplicationOptions.Load(fixture.PathName)).Register(services);
        var provider = services.BuildServiceProvider();
        await using var providerLifetime = provider.ConfigureAwait(true);

        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token).ConfigureAwait(true);

        var entry = report.Entries["database"];
        Assert.Equal(HealthStatus.Unhealthy, entry.Status);
        Assert.Equal(expected, entry.Description);
        Assert.IsAssignableFrom<NpgsqlException>(entry.Exception);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

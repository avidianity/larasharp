using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Hosting.Internal;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenantConnectionsTests
{
    [Fact]
    public async Task ReadHostsOfTheCentralServerServeOnlyTenantsOnThatServer()
    {
        Assert.Equal(["replica.internal"], (await SettingsAsync(static _ => { }).ConfigureAwait(true)).ReadHosts);
        Assert.Equal(["replica.internal"], (await SettingsAsync(static options => options.DatabaseUsername = "tenants").ConfigureAwait(true)).ReadHosts);
        Assert.Empty((await SettingsAsync(static options => options.DatabaseHost = "tenants.internal").ConfigureAwait(true)).ReadHosts);
        var port = await SettingsAsync(static options => options.DatabasePort = 6432).ConfigureAwait(true);
        Assert.Empty(port.ReadHosts);
        Assert.Equal(("primary.internal", 6432), (port.Host, port.Port));
    }

    /// <summary>A cell compares this name with the central table, so a missing half comes from the central settings.</summary>
    [Fact]
    public async Task ServerIsNamedOnlyWhenItIsNotTheCentralOne()
    {
        Assert.Null(await ServerAsync(static options => options.DatabaseUsername = "tenants").ConfigureAwait(true));
        Assert.Equal("tenants.internal:5432", await ServerAsync(static options => options.DatabaseHost = "tenants.internal").ConfigureAwait(true));
        Assert.Equal("primary.internal:6432", await ServerAsync(static options => options.DatabasePort = 6432).ConfigureAwait(true));
    }

    private static Task<string?> ServerAsync(Action<TenancyOptions> change) => UseAsync(change, static connections => connections.Server);

    private static Task<PostgresConnectionOptions> SettingsAsync(Action<TenancyOptions> change) =>
        UseAsync(change, static connections => (PostgresConnectionOptions)connections.Settings(new Tenant(Guid.NewGuid(), "aa", "aa", "UTC", TenantStatus.Active, "tenant_aa")));

    private static async Task<T> UseAsync<T>(Action<TenancyOptions> change, Func<TenantConnections, T> read)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(
            fixture.PathName,
            "DB_CONNECTION=pgsql\nDB_HOST=primary.internal\nDB_READ_HOSTS=replica.internal\nDB_PORT=5432\n",
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        var application = ApplicationOptions.Load(fixture.PathName);
        var options = new TenancyOptions();
        change(options);
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver> { ["pgsql"] = new PostgresDatabaseDriver() }, PostgresConnectionOptions.FromOptions(application.Database));
        await using var lifetime = manager.ConfigureAwait(true);
        return read(new TenantConnections(manager, application, options, new HostingEnvironment()));
    }
}

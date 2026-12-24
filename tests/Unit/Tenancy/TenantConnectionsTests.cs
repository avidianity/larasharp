using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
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

    private static async Task<DatabaseConnectionOptions> SettingsAsync(Action<TenancyOptions> change)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(
            fixture.PathName,
            "DB_CONNECTION=pgsql\nDB_HOST=primary.internal\nDB_READ_HOSTS=replica.internal\nDB_PORT=5432\n",
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        var application = ApplicationOptions.Load(fixture.PathName);
        var options = new TenancyOptions();
        change(options);
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver>(), DatabaseConnectionOptions.FromOptions(application.Database));
        await using var lifetime = manager.ConfigureAwait(true);
        var tenant = new Tenant(Guid.NewGuid(), "aa", "aa", "UTC", TenantStatus.Active, "tenant_aa");
        return new TenantConnections(manager, application, options, new HostingEnvironment()).Settings(tenant);
    }
}

using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Uses an application as its developer does: console commands, a web server, and a worker.</summary>
public sealed class TenantApplicationTests
{
    private static readonly string[] Tenants = ["aa", "bb"];

    [DatabaseTheory, EveryQueue]
    public Task ApplicationServesTwoTenants(string database, string connection) => TenancyDrivers.RunAsync(
        database,
        async workspace =>
        {
            await workspace.CreateTenantsAsync(Tenants).ConfigureAwait(false);
            workspace.AddMigration("20260301000000_colour", "alter table items add column colour text;");
            Assert.Contains("bb", await workspace.RunAsync("tenant:migrate").ConfigureAwait(false), StringComparison.Ordinal);

            var app = await TenancyWebApp.StartAsync(workspace).ConfigureAwait(false);
            await using var lifetime = app.ConfigureAwait(false);
            foreach (var code in Tenants)
            {
                var host = code + ".example.com";
                Assert.Equal(200, (await app.SendAsync("POST", host, $"/items/1/request-{code}").ConfigureAwait(false)).Status);
                Assert.Equal(200, (await app.SendAsync("POST", host, $"/jobs/{code}").ConfigureAwait(false)).Status);
            }

            Assert.Equal("[\"request-aa\"]", await app.GetAsync("aa.example.com", "/items").ConfigureAwait(false));
            await workspace.RunAsync("queue:work", "--stop-when-empty").ConfigureAwait(false);
            Assert.Equal("[\"request-aa\",\"aa\"]", await app.GetAsync("aa.example.com", "/items").ConfigureAwait(false));
            Assert.Equal("[\"request-bb\",\"bb\"]", await app.GetAsync("bb.example.com", "/items").ConfigureAwait(false));

            await workspace.RunAsync("tenant:pause", "aa").ConfigureAwait(false);
            Assert.Equal("503", await app.GetAsync("aa.example.com", "/items").ConfigureAwait(false));
            await workspace.RunAsync("tenant:resume", "aa").ConfigureAwait(false);
            await workspace.RunAsync("tenant:close", "bb").ConfigureAwait(false);
            Assert.Equal("[\"request-aa\",\"aa\"]", await app.GetAsync("aa.example.com", "/items").ConfigureAwait(false));
            Assert.Equal("404", await app.GetAsync("bb.example.com", "/items").ConfigureAwait(false));
        },
        TenantQueue.EnvironmentOf(connection));
}

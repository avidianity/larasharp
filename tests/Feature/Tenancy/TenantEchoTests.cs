using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Tenancy;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Uses the real Laravel Echo client in two tenants that share two servers, an application key, user ids and channel names.</summary>
public sealed class TenantEchoTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EchoClientsOfTwoTenantsNeverMeet(bool isHostShared)
    {
        EchoScript.RequirePrerequisites();
        var workspace = await TenancyWorkspace.CreateAsync(environment: TenantBroadcastServer.Environment
            + (isHostShared ? "\nTENANCY_SHARED_HOSTS=api.example.com\nTENANCY_HEADER=X-Tenant" : ""));
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb");
        string[] keys = isHostShared
            ? [await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket"), await TenantKeyOutput.CreateAsync(workspace, "bb", "websocket")]
            : [TenantBroadcastServer.AppKey];
        var backplane = new BackplaneModule(new FaultyBackplane());
        var first = await TenantBroadcastServer.StartAsync(workspace, backplane);
        await using var firstLifetime = first.ConfigureAwait(true);
        var second = await TenantBroadcastServer.StartAsync(workspace, backplane);
        await using var secondLifetime = second.ConfigureAwait(true);

        var (exitCode, stdout, stderr) = await EchoScript.RunAsync(
            "tenant-interop.mjs", [PortOf(first), PortOf(second), .. keys], TimeSpan.FromSeconds(60), TenancyWorkspace.Token);

        Assert.True(exitCode == 0, stdout + stderr);
        Assert.Equal("""{"scenarios":["events","presence","whispers","names","pause","close"]}""", stdout.Trim());
    }

    /// <summary>A refused handshake would make the client connect again forever, because it cannot read the status.</summary>
    [Fact]
    public async Task EchoClientStopsWhenItsPageBelongsToAnotherTenant()
    {
        EchoScript.RequirePrerequisites();
        var workspace = await TenancyWorkspace.CreateAsync(environment: TenantBroadcastServer.Environment + "\nTENANCY_SHARED_HOSTS=api.example.com");
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb");
        var key = await TenantKeyOutput.CreateAsync(workspace, "aa", "websocket");
        var app = await TenantBroadcastServer.StartAsync(workspace);
        await using var appLifetime = app.ConfigureAwait(true);

        var (exitCode, stdout, stderr) = await EchoScript.RunAsync(
            "tenant-conflict.mjs", [PortOf(app), key, "https://bb.example.com"], TimeSpan.FromSeconds(30), TenancyWorkspace.Token);

        Assert.True(exitCode == 0, stdout + stderr);
    }

    private static string PortOf(TenancyWebApp app) => new Uri(app.Web.Urls.Single()).Port.ToString(CultureInfo.InvariantCulture);
}

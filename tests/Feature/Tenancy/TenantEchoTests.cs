using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Tenancy;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Uses the real Laravel Echo client in two tenants that share two servers, an application key, user ids and channel names.</summary>
public sealed class TenantEchoTests
{
    [Fact]
    public async Task EchoClientsOfTwoTenantsNeverMeet()
    {
        EchoScript.RequirePrerequisites();
        var workspace = await TenancyWorkspace.CreateAsync(environment: TenantBroadcastServer.Environment);
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb");
        var backplane = new BackplaneModule(new FaultyBackplane());
        var first = await TenantBroadcastServer.StartAsync(workspace, backplane);
        await using var firstLifetime = first.ConfigureAwait(true);
        var second = await TenantBroadcastServer.StartAsync(workspace, backplane);
        await using var secondLifetime = second.ConfigureAwait(true);

        var (exitCode, stdout, stderr) = await EchoScript.RunAsync(
            "tenant-interop.mjs", [PortOf(first), PortOf(second), TenantBroadcastServer.AppKey], TimeSpan.FromSeconds(60), TenancyWorkspace.Token);

        Assert.True(exitCode == 0, stdout + stderr);
        Assert.Equal("""{"scenarios":["events","presence","whispers","names","pause","close"]}""", stdout.Trim());
    }

    private static string PortOf(TenancyWebApp app) => new Uri(app.Web.Urls.Single()).Port.ToString(CultureInfo.InvariantCulture);
}

using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Mcp.Endpoints;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Feature.Tenancy.OAuth;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Starts servers whose middleware is in every order, because the wrong one shares data between tenants.</summary>
public sealed class TenantPipelineTests
{
    private static readonly Dictionary<string, Action<IApplicationBuilder>> Calls = new(StringComparer.Ordinal)
    {
        ["UseCookies"] = static pipeline => pipeline.UseCookies(),
        ["UseLarasharpAuthentication"] = static pipeline => pipeline.UseLarasharpAuthentication(),
        ["UseBroadcastingSocketId"] = static pipeline => pipeline.UseBroadcastingSocketId(),
        ["UseAuthentication"] = static pipeline => pipeline.UseAuthentication(),
        ["UseAuthorization"] = static pipeline => pipeline.UseAuthorization(),
        ["MapBroadcastingAuth"] = Route(static routes => routes.MapBroadcastingAuth()),
        ["MapBroadcastingWebSockets"] = Route(static routes => routes.MapBroadcastingWebSockets()),
        ["MapOAuth"] = Route(static routes => routes.MapOAuth()),
        ["MapMcpServer"] = Route(static routes => routes.MapMcpServer("/mcp/early", "orders")),
        ["UseOwnThing"] = static pipeline => pipeline.NeedsIsolationScope("UseOwnThing"),
    };

    public static TheoryData<string> Names => [.. Calls.Keys];

    public static TheoryData<string> NamesInBranches => [.. Calls.Keys.Where(static name => name is not ("UseAuthentication" or "UseAuthorization"))];

    [Theory, MemberData(nameof(Names))]
    public async Task CallBeforeUseTenancyStopsTheServer(string name) => AssertNames(name, await RefusalAsync(pipeline =>
    {
        Calls[name](pipeline);
        pipeline.UseTenancy();
    }));

    [Theory, MemberData(nameof(NamesInBranches))]
    public async Task CallInABranchBeforeUseTenancyStopsTheServer(string name)
    {
        AssertNames(name, await RefusalAsync(pipeline => pipeline.Map("/early", branch => Calls[name](branch)).UseTenancy()));
        AssertNames(name, await RefusalAsync(pipeline => pipeline.UseWhen(static _ => true, branch => Calls[name](branch)).UseTenancy()));
        AssertNames(name, await RefusalAsync(pipeline => pipeline.Map("/early", branch =>
        {
            Calls[name](branch);
            branch.UseTenancy();
        }).UseTenancy()));
    }

    [Fact]
    public async Task CallsAfterUseTenancyStart()
    {
        await StartAsync(static pipeline => AddAll(pipeline.UseTenancy()));
        await StartAsync(static pipeline => pipeline.UseTenancy().Map("/late", AddAll));
        await StartAsync(static pipeline => pipeline.UseTenancy().UseWhen(static _ => true, AddAll));
        await StartAsync(static pipeline => pipeline.Map("/own", static branch => AddAll(branch.UseTenancy())).UseTenancy());
    }

    [Fact]
    public async Task ServerRefusesToStartWhenARequestCanMissTheMiddleware()
    {
        const string expected = "'UseTenancy' does not run for all of them. Call 'pipeline.UseTenancy();' first in 'WithMiddleware'";
        Assert.Contains(expected, await RefusalAsync(static _ => { }), StringComparison.Ordinal);
        Assert.Contains(expected, await RefusalAsync(static pipeline => pipeline.UseWhen(static _ => true, static branch => branch.UseTenancy())), StringComparison.Ordinal);
        Assert.Contains(expected, await RefusalAsync(static pipeline => pipeline.Map("/own", static branch => branch.UseTenancy())), StringComparison.Ordinal);
    }

    private static Action<IApplicationBuilder> Route(Action<IEndpointRouteBuilder> map) => pipeline =>
    {
        pipeline.UseRouting();
        pipeline.UseEndpoints(map);
    };

    private static void AddAll(IApplicationBuilder pipeline)
    {
        foreach (var add in Calls.Values)
            add(pipeline);
    }

    private static void AssertNames(string name, string message)
    {
        Assert.StartsWith($"'{name}' comes before 'UseTenancy', so it would work without a tenant. ", message, StringComparison.Ordinal);
        Assert.Contains($"Call 'pipeline.UseTenancy();' first in 'WithMiddleware' of bootstrap/Application.cs, and '{name}' after it.", message, StringComparison.Ordinal);
    }

    private static async Task<string> RefusalAsync(Action<IApplicationBuilder> middleware) =>
        (await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(middleware)).ConfigureAwait(false)).Message;

    private static async Task StartAsync(Action<IApplicationBuilder> middleware)
    {
        var workspace = await TenancyWorkspace.CreateAsync(environment: TenantOAuthApp.Environment, modules: TenantOAuthApp.Modules()).ConfigureAwait(false);
        await using var workspaceLifetime = workspace.ConfigureAwait(false);
        await workspace.RunAsync("oauth:install").ConfigureAwait(false);
        await workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
        var app = await TenancyWebApp.StartAsync(workspace, static services => services.AddAuthentication(), middleware).ConfigureAwait(false);
        await app.DisposeAsync().ConfigureAwait(false);
    }
}

using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mcp;
using System.Security.Claims;

namespace Larasharp.Tests.McpHost;

internal sealed class McpHostServiceProvider : IServiceProviderModule
{
    public const string Issuer = "https://auth.example.com";

    public void Register(IServiceCollection services)
    {
        services.AddScoped<CallMarker>();
        services.AddSingleton<CallJournal>();
        services.AddGateAbility("orders.cancel", (actor, _) =>
            ValueTask.FromResult(actor.IsInRole("manager") ? AuthorizationResponse.Allow() : AuthorizationResponse.Deny()));
        services.AddMcpServer("open", server => server
            .Title("Open orders")
            .Version("2.1.0")
            .Instructions("Look up orders by number.")
            .Json(HostJson.Default)
            .AllowedOrigins("https://trusted.example.com")
            .Tool<FindOrderTool>()
            .Tool<PingTool>()
            .Tool<ReceiptTool>()
            .Tool<BrokenTool>()
            .Tool<SlowTool>()
            .Tool<ProgressTool>()
            .Resource<GuideResource>()
            .Resource<OrderResource>()
            .Prompt<SummarizePrompt>());
        services.AddMcpServer("staff", server => server
            .Json(HostJson.Default)
            .Guard("token")
            .LocalUser((_, _) => Task.FromResult<ClaimsPrincipal?>(TokenGuard.User("local", "manager")))
            .Tool<WhoAmITool>()
            .Tool<CancelOrderTool>()
            .Tool<OwnerTool>());
        services.AddMcpServer("partners", server => server
            .Json(HostJson.Default)
            .Guard("token")
            .OAuth(oauth => oauth.AuthorizationServer(Issuer).Scopes("orders:read"))
            .Tool<WhoAmITool>()
            .Tool<ExportTool>()
            .Resource<ExportResource>()
            .Prompt<ExportPrompt>());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        services.GetRequiredService<AuthGuardRegistry>().ViaRequest("token", TokenGuard.ResolveAsync);
        return Task.CompletedTask;
    }
}

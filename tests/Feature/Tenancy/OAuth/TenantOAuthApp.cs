using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Endpoints;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Framework.Tenancy.Routing;
using Larasharp.Tests.Support.OAuth;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy.OAuth;

/// <summary>An application where each tenant is an authorization server and serves MCP.</summary>
internal sealed class TenantOAuthApp : IAsyncDisposable
{
    private static readonly Lazy<string> SharedKey = new(() => SigningKeys.Generate());

    private TenantOAuthApp(TenancyWorkspace workspace, TenancyWebApp web)
    {
        Workspace = workspace;
        Web = web;
    }

    internal static string Environment => $"OAUTH_PRIVATE_KEY={SharedKey.Value}\nOAUTH_CONSENT_URL=https://admin.example.com/consent\n";

    internal TenancyWorkspace Workspace { get; }

    internal TenancyWebApp Web { get; }

    internal static async Task<TenancyWorkspace> WorkspaceAsync(string? postgres = null, string? environment = null)
    {
        var workspace = await TenancyWorkspace.CreateAsync(postgres, Environment + environment,
            new OAuthServiceProvider(), new McpServiceProvider(), new OrdersModule()).ConfigureAwait(false);
        workspace.Configure = settings => settings.Change<OAuthOptions>(static (options, _) =>
        {
            options.RequestsPerMinute = 10_000;
            options.RegistrationsPerMinute = 10_000;
            options.DynamicClientRegistration = true;
            options.Scope("orders:read", "Read your orders");
            options.Resource("https://admin.example.com/api", new Uri("https://admin.example.com/.well-known/oauth-protected-resource/api"));
            options.Resource("https://admin.example.com/mcp/orders");
            return options;
        });
        return workspace;
    }

    internal static async Task<TenantOAuthApp> StartAsync(string? postgres = null, bool isCentral = false, string? environment = null)
    {
        var workspace = await WorkspaceAsync(postgres, environment).ConfigureAwait(false);
        await workspace.RunAsync("oauth:install").ConfigureAwait(false);
        await workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        var web = await TenancyWebApp.StartAsync(
            workspace,
            services => services.AddTransient(_ => new TenantOrdersController()),
            routes: routes => Map(routes, isCentral),
            controllers: [typeof(TenantOrdersController)]).ConfigureAwait(false);
        return new TenantOAuthApp(workspace, web);
    }

    /// <summary>Creates a public client in one tenant and returns its ID.</summary>
    internal async Task<string> CreateClientAsync(string code)
    {
        var id = string.Empty;
        await TenancyWorkspace.InTenantAsync(Web.Web.Services, code, async services =>
        {
            var created = await services.GetRequiredService<IOAuthClients>().CreateAsync(
                new NewOAuthClient("Reports") { IsConfidential = false, RedirectUris = [OAuthBrowser.Callback] },
                TenancyWorkspace.Token).ConfigureAwait(false);
            id = created.Client.Id;
        }).ConfigureAwait(false);
        Assert.NotEmpty(id);
        return id;
    }

    private static void Map(WebApplication routes, bool isCentral)
    {
        var oauth = routes.MapOAuth();
        if (isCentral)
            oauth.WithMetadata(new CentralRouteAttribute());
        routes.MapMcpServer("/mcp/orders", "orders");
        routes.MapMcpServer("/mcp/signed-in", "signed-in");
    }

    public async ValueTask DisposeAsync()
    {
        await Web.DisposeAsync().ConfigureAwait(false);
        await Workspace.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class OrdersModule : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            services.AddMcpServer("orders", server => server
                .Guard("oauth")
                .OAuth(oauth => oauth
                    .AuthorizationServer("https://admin.example.com")
                    .AuthorizationServer("https://login.partner.example")
                    .Scopes("orders:read"))
                .Tool<TenantNameTool>());

            // The test server signs its user in, without the guard of this framework.
            services.AddMcpServer("signed-in", server => server
                .Guard("test")
                .OAuth(oauth => oauth.AuthorizationServer("https://login.partner.example"))
                .Tool<TenantNameTool>());
        }
    }
}

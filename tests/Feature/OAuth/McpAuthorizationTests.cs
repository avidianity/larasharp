using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Endpoints;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.OAuth;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

/// <summary>Uses the OAuth package as the authorization server of an MCP server in the same application.</summary>
[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The HTTP client and the MCP client own them.")]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Dependency injection creates them.")]
public sealed class McpAuthorizationTests
{
    private const string Resource = OAuthTestApp.Issuer + "/mcp/orders";
    private const string MetadataUrl = OAuthTestApp.Issuer + "/.well-known/oauth-protected-resource/mcp/orders";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnMcpClientDiscoversSignsInAndAsksForMoreScopes()
    {
        await using var app = await StartAsync();
        var requests = new List<Dictionary<string, string>>();
        using var http = new HttpClient(new LoopbackHandler(new Uri(app.Web.Urls.Single())));
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(Resource),
            TransportMode = HttpTransportMode.StreamableHttp,
            OAuth = new ClientOAuthOptions
            {
                ClientId = await app.CreatePublicClientAsync(),
                RedirectUri = new Uri(OAuthBrowser.Callback),
                AuthorizationCallbackHandler = (context, _) => ApproveAsync(app, context.AuthorizationUri, requests),
            },
        }, http);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: Token);

        Assert.Equal(["who-am-i"], (await client.ListToolsAsync(cancellationToken: Token)).Select(tool => tool.Name));
        Assert.Equal("alice", Text(await client.CallToolAsync("who-am-i", cancellationToken: Token)));
        var first = Assert.Single(requests);
        Assert.Equal((Resource, "S256", "orders:read"), (first["resource"], first["code_challenge_method"], first["scope"]));

        Assert.Equal("changed", Text(await client.CallToolAsync("change-orders", cancellationToken: Token)));
        Assert.Equal(["orders:read", "orders:write"], requests[^1]["scope"].Split(' ').Order(StringComparer.Ordinal));
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task OnlyALiveTokenForThisServerWithTheScopeIsAccepted()
    {
        await using var app = await StartAsync();
        var client = await app.CreatePublicClientAsync();
        (await CallAsync(app, null)).AssertUnauthorized()
            .AssertHeader("WWW-Authenticate", $"Bearer resource_metadata=\"{MetadataUrl}\", scope=\"orders:read\"");
        (await app.Http.GetAsync(new Uri(MetadataUrl).AbsolutePath, Token)).AssertOk()
            .AssertJsonPath("resource", Resource).AssertJsonPath("authorization_servers.0", OAuthTestApp.Issuer);
        (await app.Http.GetAsync("/.well-known/oauth-authorization-server", Token)).AssertOk().AssertJsonPath("issuer", OAuthTestApp.Issuer);

        var reader = await SignInAsync(app, client, "orders:read", Resource);
        (await CallAsync(app, reader, "who-am-i")).AssertOk().AssertSee("alice");
        (await CallAsync(app, reader)).AssertForbidden().AssertHeader(
            "WWW-Authenticate", $"Bearer error=\"insufficient_scope\", resource_metadata=\"{MetadataUrl}\", scope=\"orders:read orders:write\"");
        (await app.OrdersAsync(reader)).AssertUnauthorized();

        var writer = await SignInAsync(app, client, "orders:read orders:write", Resource);
        (await CallAsync(app, writer)).AssertOk().AssertSee("changed");
        var otherResource = await SignInAsync(app, client, "orders:read orders:write", OAuthTestApp.Api);
        var invalid = $"Bearer error=\"invalid_token\", resource_metadata=\"{MetadataUrl}\", scope=\"orders:read\"";
        (await CallAsync(app, otherResource)).AssertUnauthorized().AssertHeader("WWW-Authenticate", invalid);

        Assert.True(await app.UseAsync<IOAuthClients, bool>(clients => clients.RevokeAsync(client, Token)));
        (await CallAsync(app, writer)).AssertUnauthorized().AssertHeader("WWW-Authenticate", invalid);
    }

    private static Task<OAuthTestApp> StartAsync() => OAuthTestApp.StartAsync(
        options => options.Resource(Resource, new Uri(MetadataUrl)),
        modules: [new McpServiceProvider(), new OrdersModule()],
        routes: routes => routes.MapMcpServer("/mcp/orders", "orders"));

    private static async Task<AuthorizationResult?> ApproveAsync(OAuthTestApp app, Uri address, List<Dictionary<string, string>> requests)
    {
        var parameters = OAuthBrowser.Query(address.AbsoluteUri);
        requests.Add(parameters);
        var browser = new OAuthBrowser(app);
        var id = await browser.BeginAsync(parameters!);
        var answer = OAuthBrowser.Query((await browser.DecideAsync(id)).AssertOk().JsonPath("redirect_to")!);
        return new AuthorizationResult { Code = answer["code"], State = answer["state"], Iss = answer["iss"] };
    }

    private static async Task<string> SignInAsync(OAuthTestApp app, string client, string scope, string resource)
    {
        var browser = new OAuthBrowser(app);
        var request = browser.Request(client, scope);
        request["resource"] = resource;
        var form = browser.CodeForm(client, await browser.GetCodeAsync(request));
        form["resource"] = resource;
        return (await app.TokenAsync(form)).AssertOk().JsonPath("access_token")!;
    }

    private static async Task<TestResponse> CallAsync(OAuthTestApp app, string? token, string tool = "change-orders")
    {
        var message = $$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{{tool}}}"}}""";
        using var body = new StringContent(message, Encoding.UTF8, "application/json");
        var http = app.Http.WithHeader("Accept", "application/json, text/event-stream");
        return await (token is null ? http : http.WithBearerToken(token)).SendAsync(HttpMethod.Post, "/mcp/orders", body, Token);
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private sealed class OrdersModule : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => services.AddMcpServer("orders", server => server
            .Guard("oauth")
            .OAuth(oauth => oauth.AuthorizationServer(OAuthTestApp.Issuer).Scopes("orders:read"))
            .Tool<WhoAmI>()
            .Tool<ChangeOrders>());
    }

    [McpTool("who-am-i", "Names the caller.")]
    internal sealed class WhoAmI : McpTool<McpNoInput>
    {
        protected override Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(McpResult.Text(request.User?.FindFirst("sub")?.Value ?? "client"));
    }

    [McpTool("change-orders", "Changes orders.", Scopes = ["orders:write"])]
    internal sealed class ChangeOrders : McpTool<McpNoInput>
    {
        protected override Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(McpResult.Text("changed"));
    }

    /// <summary>Sends requests for the public address to the test server.</summary>
    private sealed class LoopbackHandler(Uri server) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri(server, request.RequestUri!.PathAndQuery);
            return base.SendAsync(request, cancellationToken);
        }
    }
}

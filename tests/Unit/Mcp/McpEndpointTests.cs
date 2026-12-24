using Larasharp.Framework.Authentication;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Endpoints;
using Larasharp.Framework.Mcp.Server;
using Larasharp.Framework.Testing;
using Larasharp.Tests.McpHost;
using ModelContextProtocol.Server;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
public sealed class McpEndpointTests
{
    private const string Resource = "https://api.example.com";
    private const string Metadata = Resource + "/.well-known/oauth-protected-resource";
    private const string Call = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"who-am-i"}}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AUserFromMiddlewareIsAcceptedOnlyForANamedGuard()
    {
        await using var app = await StartAsync();
        Claim[] audience = [new("aud", Resource)];
        var accepted = await PostAsync(app.Client.ActingAs("ada", claims: audience, authenticationType: "token"));
        accepted.AssertOk().AssertSee("\"current_user\":\"ada\"");
        var otherGuard = await PostAsync(app.Client.ActingAs("ada", claims: audience, authenticationType: "session"));
        otherGuard.AssertUnauthorized().AssertHeader("WWW-Authenticate", $"Bearer resource_metadata=\"{Metadata}\"");
        var otherAudience = await PostAsync(app.Client.ActingAs("ada", authenticationType: "token"));
        otherAudience.AssertUnauthorized().AssertHeader("WWW-Authenticate", $"Bearer error=\"invalid_token\", resource_metadata=\"{Metadata}\"");
    }

    [Fact]
    public async Task AServerWithoutScopesPublishesNone()
    {
        await using var app = await StartAsync();
        var document = await app.Client.GetAsync("/.well-known/oauth-protected-resource", Token);
        document.AssertOk().AssertJsonPath("resource", Resource).AssertDontSee("scopes_supported");
    }

    [Fact]
    public async Task AnEndpointMappedWithoutMapMcpServerIsRefused()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => McpEndpoint.ConfigureAsync(new DefaultHttpContext(), new McpServerOptions(), Token));
        Assert.Contains("MapMcpServer(pattern, name)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ServersOfferOnlyWhatTheyRegister()
    {
        var server = new ServiceCollection().AddMcpServer("docs", docs => docs.Prompt<ExportPrompt>())
            .BuildServiceProvider().GetRequiredService<McpServerDefinition>();
        var options = new McpServerOptions();
        McpProtocolServer.Configure(options, server, new McpHttpScope(new DefaultHttpContext()));
        Assert.NotNull(options.Handlers.GetPromptHandler);
        Assert.Null(options.Handlers.CallToolHandler);
        Assert.Null(options.Handlers.ReadResourceHandler);
    }

    private static async Task<TestApplication> StartAsync()
    {
        var app = await McpTestHost
            .Create(services => services.AddScoped<CallMarker>().AddMcpServer("callers", server => server
                .Json(HostJson.Default)
                .Guard("token")
                .OAuth(oauth => oauth.AuthorizationServer(McpHostServiceProvider.Issuer).Resource(Resource))
                .Tool<WhoAmITool>()))
            .MapRoutes(routes => routes.MapMcpServer("/mcp", "callers"))
            .BuildHttpAsync(Token);
        app.Services.GetRequiredService<AuthGuardRegistry>().ViaRequest("token", TokenGuard.ResolveAsync);
        return app;
    }

    private static async Task<TestResponse> PostAsync(TestClient client)
    {
        using var body = new StringContent(Call, Encoding.UTF8, "application/json");
        return await client.WithHeader("Accept", "application/json, text/event-stream").SendAsync(HttpMethod.Post, "/mcp", body, Token);
    }
}

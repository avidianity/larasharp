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
        var server = new ServiceCollection().AddMcpServer("docs", docs => docs.StdioOnly().Prompt<ExportPrompt>())
            .BuildServiceProvider().GetRequiredService<McpServerDefinition>();
        var options = new McpServerOptions();
        McpProtocolServer.Configure(options, server, new McpHttpScope(new DefaultHttpContext()));
        Assert.NotNull(options.Handlers.GetPromptHandler);
        Assert.Null(options.Handlers.CallToolHandler);
        Assert.Null(options.Handlers.ReadResourceHandler);
    }

    [Theory]
    [InlineData("staging", false, true)]
    [InlineData("production", false, true)]
    [InlineData("local", false, false)]
    [InlineData("testing", false, false)]
    [InlineData("production", true, false)]
    public async Task OpenServersAreNamedInAStartupWarning(string environment, bool allowed, bool warns)
    {
        using var logs = new WarningCapture();
        await using var app = await McpTestHost
            .Create(services => services
                .AddLogging(logging => logging.AddProvider(logs))
                .AddMcpServer("docs", server => _ = allowed ? server.AllowAnonymous() : server)
                .AddMcpServer("unmapped", _ => { })
                .AddMcpServer("private", server => server.Guard("api")))
            .MapRoutes(routes =>
            {
                routes.MapMcpServer("/docs", "docs");
                routes.MapMcpServer("/private", "private");
            })
            .WithEnv("APP_ENV", environment)
            .WithEnv("DB_CONNECTION", "sqlite")
            .WithEnv("DB_DATABASE", "database.sqlite")
            .WithEnv("FILESYSTEM_KEY", new string('a', 64))
            .BuildHttpAsync(Token);
        var warnings = logs.Messages.Where(message => message.Contains("MCP server", StringComparison.Ordinal)).ToArray();
        if (warns)
            Assert.Contains("'docs' at /docs", Assert.Single(warnings), StringComparison.Ordinal);
        else
            Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("notes://team/scoped-plan", "aud=x", "team")]
    [InlineData("notes://team/scoped-plan", "notes:secret", "scoped")]
    public async Task AResourceTheTokenCoversAnswersBeforeAScopeIsAskedFor(string address, string scope, string expected)
    {
        await using var app = await StartAsync(server => server.Resource<McpNotes.TeamNote>().Resource<McpNotes.ScopedNote>());
        var client = app.Client.ActingAs("ada", claims: [new("aud", Resource), new("scope", scope)], authenticationType: "token");
        var message = """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"URI"}}""".Replace("URI", address, StringComparison.Ordinal);
        (await PostAsync(client, message)).AssertOk().AssertSee($"\"text\":\"{expected}\"");
    }

    private static async Task<TestApplication> StartAsync(Action<McpServerBuilder>? configure = null)
    {
        var app = await McpTestHost
            .Create(services => services.AddScoped<CallMarker>().AddMcpServer("callers", server =>
            {
                server
                    .Json(HostJson.Default)
                    .Guard("token")
                    .OAuth(oauth => oauth.AuthorizationServer(McpHostServiceProvider.Issuer).Resource(Resource))
                    .Tool<WhoAmITool>();
                configure?.Invoke(server);
            }))
            .MapRoutes(routes => routes.MapMcpServer("/mcp", "callers"))
            .BuildHttpAsync(Token);
        app.Services.GetRequiredService<AuthGuardRegistry>().ViaRequest("token", TokenGuard.ResolveAsync);
        return app;
    }

    private static async Task<TestResponse> PostAsync(TestClient client, string message = Call)
    {
        using var body = new StringContent(message, Encoding.UTF8, "application/json");
        return await client.WithHeader("Accept", "application/json, text/event-stream").SendAsync(HttpMethod.Post, "/mcp", body, Token);
    }

    [Fact]
    public async Task BatchRequestInspectsAllItemsForPrimitiveScopes()
    {
        await using var app = await StartAsync(server => server.Resource<McpNotes.ScopedNote>());
        var client = app.Client.ActingAs("ada", claims: [new("aud", Resource)], authenticationType: "token");
        var batch = """
            [
              {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"who-am-i"}},
              {"jsonrpc":"2.0","id":2,"method":"resources/read","params":{"uri":"notes://team/scoped-plan"}}
            ]
            """;
        var response = await PostAsync(client, batch);
        response.AssertForbidden();
    }

    [Fact]
    public async Task ScopeReaderEnforcesBodySizeCapWithPayloadTooLarge()
    {
        var server = new ServiceCollection()
            .AddMcpServer("docs", docs => docs.Tool<WhoAmITool>())
            .BuildServiceProvider()
            .GetRequiredService<McpServerDefinition>();
        var payload = Encoding.UTF8.GetBytes(new string('a', 128));

        var withHeader = new DefaultHttpContext();
        withHeader.Request.Body = new MemoryStream(payload);
        withHeader.Request.ContentLength = payload.Length;
        var headerError = await Assert.ThrowsAsync<Larasharp.Framework.Http.Exceptions.HttpException>(
            () => McpScopeReader.ReadAsync(withHeader, server, new HashSet<string>(StringComparer.Ordinal), maxBodyBytes: 64));
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, headerError.Status);

        var streaming = new DefaultHttpContext();
        streaming.Request.Body = new MemoryStream(payload);
        var streamError = await Assert.ThrowsAsync<Larasharp.Framework.Http.Exceptions.HttpException>(
            () => McpScopeReader.ReadAsync(streaming, server, new HashSet<string>(StringComparer.Ordinal), maxBodyBytes: 64));
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, streamError.Status);
    }

    [Theory]
    [InlineData("https://app.example.com", "https://app.example.com")]
    [InlineData("http://localhost:8080", "http://localhost:8080")]
    [InlineData("https://user:pass@app.example.com", null)]
    [InlineData("ftp://app.example.com", null)]
    [InlineData("javascript://app.example.com", null)]
    public void OriginParserRejectsUserInfoAndNonHttpSchemes(string input, string? expected) =>
        Assert.Equal(expected, McpOrigin.TryParse(input));
}

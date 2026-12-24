using Larasharp.Framework.Http;
using Larasharp.Tests.McpHost;
using Larasharp.Tests.Support.Http;
using ModelContextProtocol.Protocol;
using ModelContextProtocol;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Feature.Mcp;

[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
public sealed class McpSecurityTests
{
    private const string MetadataUrl = McpHttpServer.PublicUrl + "/.well-known/oauth-protected-resource/mcp/partners";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("https://evil.example.com", HttpStatusCode.Forbidden)]
    [InlineData("http://orders.example.com", HttpStatusCode.Forbidden)]
    [InlineData("null", HttpStatusCode.Forbidden)]
    [InlineData("https://orders.example.com", HttpStatusCode.OK)]
    [InlineData("https://trusted.example.com", HttpStatusCode.OK)]
    [InlineData(null, HttpStatusCode.OK)]
    public async Task OnlyKnownOriginsMayCall(string? origin, HttpStatusCode expected)
    {
        await using var server = await McpHttpServer.StartAsync();
        using var response = await server.PostAsync("open", McpHttpServer.Message("tools/list"), origin: origin);
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task GuardsProtectAServerAndHiddenToolsLookMissing()
    {
        await using var server = await McpHttpServer.StartAsync();
        using var anonymous = await server.PostAsync("staff", McpHttpServer.Message("tools/list"));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Bearer", anonymous.Headers.WwwAuthenticate.ToString());

        await using var clerk = await server.ConnectAsync("staff", "sub=ada");
        await using var manager = await server.ConnectAsync("staff", "sub=grace&role=manager");
        await using var owner = await server.ConnectAsync("staff", "sub=owner");
        Assert.Equal(["who-am-i"], await NamesAsync(clerk));
        Assert.Equal(["cancel-order", "who-am-i"], await NamesAsync(manager));
        Assert.Equal(["owner-report", "who-am-i"], await NamesAsync(owner));

        var hidden = await Assert.ThrowsAsync<McpProtocolException>(async () =>
            await clerk.CallToolAsync("cancel-order", McpProtocolTests.Arguments("A-1"), cancellationToken: Token));
        var missing = await Assert.ThrowsAsync<McpProtocolException>(async () =>
            await clerk.CallToolAsync("no-such-tool", cancellationToken: Token));
        Assert.Equal(McpErrorCode.InvalidParams, hidden.ErrorCode);
        Assert.Equal(missing.Message.Replace("no-such-tool", "cancel-order", StringComparison.Ordinal), hidden.Message);
        var allowed = await manager.CallToolAsync("cancel-order", McpProtocolTests.Arguments("A-1"), cancellationToken: Token);
        Assert.Equal("Canceled A-1.", Assert.IsType<TextContentBlock>(Assert.Single(allowed.Content)).Text);
    }

    [Fact]
    public async Task TheResourceMetadataNamesTheAuthorizationServer()
    {
        await using var server = await McpHttpServer.StartAsync();
        using var response = await server.Http.GetPathAsync("/.well-known/oauth-protected-resource/mcp/partners");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        var document = await TestApi.ReadAsync(response);
        Assert.Equal(McpHttpServer.PublicUrl + "/mcp/partners", (string?)document["resource"]);
        Assert.Equal([McpHostServiceProvider.Issuer], document["authorization_servers"]!.AsArray().Select(item => (string?)item));
        Assert.Equal(["orders:read", "orders:export"], document["scopes_supported"]!.AsArray().Select(item => (string?)item));
        using var other = await server.Http.GetPathAsync("/.well-known/oauth-protected-resource/mcp/open");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized, "Bearer resource_metadata=\"" + MetadataUrl + "\", scope=\"orders:read\"")]
    [InlineData(
        "aud=x", HttpStatusCode.Unauthorized, "Bearer error=\"invalid_token\", resource_metadata=\"" + MetadataUrl + "\", scope=\"orders:read\"")]
    [InlineData(
        "sub=ada&aud=https://other.example.com&scope=orders:read",
        HttpStatusCode.Unauthorized,
        "Bearer error=\"invalid_token\", resource_metadata=\"" + MetadataUrl + "\", scope=\"orders:read\"")]
    [InlineData(
        "sub=ada&aud=https://orders.example.com/mcp/partners",
        HttpStatusCode.Forbidden,
        "Bearer error=\"insufficient_scope\", resource_metadata=\"" + MetadataUrl + "\", scope=\"orders:read\"")]
    public async Task OAuthChallengesTellTheClientWhatToDo(string? token, HttpStatusCode status, string challenge)
    {
        await using var server = await McpHttpServer.StartAsync();
        using var response = await server.PostAsync("partners", McpHttpServer.Message("tools/list"), token);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(challenge, response.Headers.GetValues("WWW-Authenticate").Single());
    }

    [Theory]
    [InlineData("tools/call", """{"name":"export-orders"}""")]
    [InlineData("resources/read", """{"uri":"exports://7"}""")]
    [InlineData("prompts/get", """{"name":"export-plan"}""")]
    public async Task PrimitiveScopesAskForMoreAccess(string method, string parameters)
    {
        await using var server = await McpHttpServer.StartAsync();
        var message = McpHttpServer.Message(method, parameters);
        using var refused = await server.PostAsync("partners", message, McpHttpServer.PartnerToken);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("scope=\"orders:read orders:export\"", refused.Headers.GetValues("WWW-Authenticate").Single(), StringComparison.Ordinal);

        using var allowed = await server.PostAsync("partners", message, McpHttpServer.PartnerToken + " orders:export");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Contains("\"result\"", await allowed.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListsHidePrimitivesTheTokenHasNoScopeFor()
    {
        await using var server = await McpHttpServer.StartAsync();
        await using var reader = await server.ConnectAsync("partners", McpHttpServer.PartnerToken);
        await using var exporter = await server.ConnectAsync("partners", McpHttpServer.PartnerToken + " orders:export");
        Assert.Equal(["who-am-i"], await NamesAsync(reader));
        Assert.Empty(await reader.ListPromptsAsync(cancellationToken: Token));
        Assert.Empty(await reader.ListResourceTemplatesAsync(cancellationToken: Token));
        Assert.Equal(["export-orders", "who-am-i"], await NamesAsync(exporter));
        Assert.Single(await exporter.ListPromptsAsync(cancellationToken: Token));
        Assert.Single(await exporter.ListResourceTemplatesAsync(cancellationToken: Token));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"export-orders\"}}]")]
    [InlineData("not json")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call"}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":["export-orders"]}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":7}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"no-such-tool"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"prompts/get","params":{}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"prompts/get","params":{"name":"no-such-prompt"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"other://7"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":7}""")]
    public async Task UnusualBodiesNeverRunAScopedTool(string body)
    {
        await using var server = await McpHttpServer.StartAsync();
        using var response = await server.PostAsync("partners", body, McpHttpServer.PartnerToken);
        Assert.DoesNotContain("exported", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.True((int)response.StatusCode < 500, response.StatusCode.ToString());
    }

    [Theory]
    [InlineData("tools/call", """{"name":"\ud800"}""")]
    [InlineData("tools/call", """{"name":"who-am-i","\ud800":1}""")]
    [InlineData("prompts/get", """{"name":"\ud800"}""")]
    [InlineData("resources/read", """{"uri":"\ud800"}""")]
    [InlineData("resources/read", """{"uri":"exports://\ud800"}""")]
    [InlineData("\\ud800", "{}")]
    public async Task TextThatIsNotUnicodeGetsAProtocolError(string method, string parameters)
    {
        await using var server = await McpHttpServer.StartAsync();
        foreach (var name in new[] { "open", "partners" })
        {
            using var response = await server.PostAsync(name, McpHttpServer.Message(method, parameters), McpHttpServer.PartnerToken);
            var body = await response.Content.ReadAsStringAsync(Token);
            Assert.True((int)response.StatusCode < 500, $"{name}: {response.StatusCode} {body}");
            Assert.Contains("\"error\"", body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("open")]
    [InlineData("partners")]
    public async Task OversizedBodiesAreRefused(string name)
    {
        await using var server = await McpHttpServer.StartAsync();
        var body = McpHttpServer.Message("tools/call", """{"name":"ping","arguments":{"x":"PAD"}}""".Replace("PAD", new string('x', 70_000), StringComparison.Ordinal));
        using var response = await server.PostAsync(name, body, McpHttpServer.PartnerToken);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task TheFrameworkRateLimitApplies()
    {
        await using var server = await McpHttpServer.StartAsync(http => http.RateLimits[HttpOptions.DefaultLimiter] = 1);
        using var first = await server.PostAsync("open", McpHttpServer.Message("tools/list"));
        using var second = await server.PostAsync("open", McpHttpServer.Message("tools/list"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    private static async Task<IEnumerable<string>> NamesAsync(ModelContextProtocol.Client.McpClient client) =>
        (await client.ListToolsAsync(cancellationToken: Token)).Select(tool => tool.Name);
}

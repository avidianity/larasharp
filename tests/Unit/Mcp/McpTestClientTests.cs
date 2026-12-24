using Larasharp.Framework.Mcp.Testing;
using Larasharp.Tests.McpHost;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

public sealed class McpTestClientTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ToolsCanBeTestedWithAnActingUser()
    {
        await using var app = McpTestHost.Build();
        var staff = app.Services.Mcp("staff");

        (await staff.ActingAs("ada", "manager").CallToolAsync("cancel-order", """{"order_number":"A-1"}""", Token))
            .AssertOk()
            .AssertSee("Canceled A-1.")
            .AssertDontSee("A-2");
        (await staff.ActingAs("ada").CallToolAsync("cancel-order", """{"order_number":"A-1"}""", Token)).AssertRefused();
        (await staff.CallToolAsync("missing", cancellationToken: Token)).AssertRefused().AssertSee("Unknown tool: missing");
        var caller = (await staff.ActingAs("ada").CallToolAsync("who-am-i", cancellationToken: Token)).AssertOk();
        Assert.Equal("ada", caller.Structured!.Value.GetProperty("current_user").GetString());
        Assert.Equal(["owner-report", "who-am-i"], (await staff.ActingAs("owner").ListToolsAsync(Token)).Select(tool => tool.Name));
    }

    [Fact]
    public async Task EveryPrimitiveHasATestCall()
    {
        await using var app = McpTestHost.Build();
        var open = app.Services.Mcp("open");

        (await open.CallToolAsync("find-order", """{"order_number":"A-1","max_lines":1}""", Token))
            .AssertStructured("""{"order_number":"A-1","status":"in_transit","lines":["Keyboard"]}""");
        (await open.CallToolAsync("find-order", """{"order_number":"A-1","max_lines":0}""", Token)).AssertError().AssertSee("max_lines: ");
        app.Services.GetRequiredService<CallJournal>().ProgressSeen.SetResult();
        (await open.CallToolAsync("import", cancellationToken: Token)).AssertOk().AssertSee("imported");
        Assert.IsType<ImageContentBlock>(Assert.Single((await open.CallToolAsync("receipt", cancellationToken: Token)).Content));
        (await open.ReadResourceAsync("orders://orders/A-1", Token)).AssertOk().AssertSee("Order A-1");
        (await open.ReadResourceAsync("orders://orders/B-1", Token)).AssertRefused();
        (await open.GetPromptAsync("summarize-order", """{"order_number":"A-1"}""", Token)).AssertOk().AssertSee("50 words");
        (await open.GetPromptAsync("summarize-order", """{"order_number":"A-1","formal":"maybe"}""", Token)).AssertRefused().AssertSee("formal");
        (await open.GetPromptAsync("summarize-order", """{"order_number":"A-1","formal":true}""", Token)).AssertSee("Certainly.");
        (await open.GetPromptAsync("missing", cancellationToken: Token)).AssertRefused();
        Assert.Equal("guide", Assert.Single(await open.ListResourcesAsync(Token)).Name);
        Assert.Equal("Summarize", Assert.Single(await open.ListPromptsAsync(Token)).Title);
    }

    [Fact]
    public async Task ScopesLimitWhatATestCallerMayUse()
    {
        await using var app = McpTestHost.Build();
        var partners = app.Services.Mcp("partners").ActingAs("ada");
        (await partners.WithScopes("orders:read").CallToolAsync("export-orders", cancellationToken: Token)).AssertRefused();
        (await partners.WithScopes("orders:read").GetPromptAsync("export-plan", cancellationToken: Token)).AssertRefused();
        (await partners.WithScopes("orders:read", "orders:export").CallToolAsync("export-orders", cancellationToken: Token)).AssertOk();
    }

    [Fact]
    public async Task OAuthServersRefuseATestCallerWithoutTheRequiredScopes()
    {
        await using var app = McpTestHost.Build();
        var partners = app.Services.Mcp("partners").ActingAs("ada");
        foreach (var client in new[] { partners, partners.WithScopes("orders:export") })
        {
            (await client.CallToolAsync("who-am-i", cancellationToken: Token)).AssertRefused().AssertSee("WithScopes(\"orders:read\")");
            (await client.ReadResourceAsync("exports://7", Token)).AssertRefused().AssertSee("orders:read");
            var list = await Assert.ThrowsAsync<McpAssertionException>(() => client.ListToolsAsync(Token));
            Assert.Contains("orders:read", list.Message, StringComparison.Ordinal);
        }

        (await partners.WithScopes("orders:read").CallToolAsync("who-am-i", cancellationToken: Token)).AssertOk();
    }

    [Fact]
    public async Task FailedAssertionsShowTheResult()
    {
        await using var app = McpTestHost.Build();
        var ping = await app.Services.Mcp("open").CallToolAsync("ping", cancellationToken: Token);
        Action[] wrong =
        [
            () => ping.AssertError(), () => ping.AssertRefused(), () => ping.AssertSee("other"),
            () => ping.AssertDontSee("pong"), () => ping.AssertStructured("{}"),
        ];
        Assert.All(wrong, check => Assert.Contains("Result: pong", Assert.Throws<McpAssertionException>(check).Message, StringComparison.Ordinal));
        var broken = await app.Services.Mcp("open").CallToolAsync("broken", """{"order_number":"A-1"}""", Token);
        broken.AssertError().AssertDontSee(BrokenTool.Secret);
        Assert.Equal(BrokenTool.Secret, broken.Exception!.Message);
        Assert.Same(broken.Exception, Assert.Throws<McpAssertionException>(() => broken.AssertOk()).InnerException);
    }
}

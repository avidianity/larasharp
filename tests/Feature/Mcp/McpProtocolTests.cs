using Larasharp.Tests.McpHost;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Feature.Mcp;

[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
public sealed class McpProtocolTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    public async Task ToolsWorkForEveryProtocolVersion(string version)
    {
        await using var server = await McpHttpServer.StartAsync();
        await using var client = await server.ConnectAsync("open", version: version);

        Assert.Equal(version, client.NegotiatedProtocolVersion);
        Assert.Equal("2.1.0", client.ServerInfo!.Version);
        Assert.Equal("Look up orders by number.", client.ServerInstructions);
        var tools = await client.ListToolsAsync(cancellationToken: Token);
        Assert.Equal(["broken", "find-order", "import", "ping", "receipt", "slow"], tools.Select(tool => tool.Name));

        var found = await client.CallToolAsync("find-order", Arguments("A-7"), cancellationToken: Token);
        Assert.NotEqual(true, found.IsError);
        Assert.Equal("in_transit", found.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.Contains("A-7", Assert.IsType<TextContentBlock>(Assert.Single(found.Content)).Text, StringComparison.Ordinal);

        var receipt = await client.CallToolAsync("receipt", cancellationToken: Token);
        var image = Assert.IsType<ImageContentBlock>(Assert.Single(receipt.Content));
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(ReceiptTool.Image, image.DecodedData.ToArray());
    }

    [Fact]
    public async Task InvalidInputIsAToolErrorTheModelCanCorrect()
    {
        await using var server = await McpHttpServer.StartAsync();
        await using var client = await server.ConnectAsync("open");

        var missing = await client.CallToolAsync("find-order", cancellationToken: Token);
        var tooLong = await client.CallToolAsync("find-order", Arguments("A-100000000000"), cancellationToken: Token);
        var unknown = await client.CallToolAsync(
            "find-order", new Dictionary<string, object?> { ["order_number"] = "A-1", ["color"] = "red" }, cancellationToken: Token);
        var wrongNumber = await client.CallToolAsync("find-order", Arguments("B-1"), cancellationToken: Token);

        Assert.All([missing, tooLong, unknown, wrongNumber], result => Assert.True(result.IsError));
        Assert.Contains("order_number", Text(missing), StringComparison.Ordinal);
        Assert.Contains("order_number: ", Text(tooLong), StringComparison.Ordinal);
        Assert.Contains("color", Text(unknown), StringComparison.Ordinal);
        Assert.Equal("No order has this number. Order numbers start with A-.", Text(wrongNumber));
        Assert.All([missing, tooLong, unknown], result => Assert.DoesNotContain("   at ", Text(result), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("2026-07-28", McpErrorCode.InvalidParams)]
    [InlineData("2025-06-18", McpErrorCode.ResourceNotFound)]
    public async Task ResourcesAndPromptsWork(string version, McpErrorCode notFound)
    {
        await using var server = await McpHttpServer.StartAsync();
        await using var client = await server.ConnectAsync("open", version: version);

        Assert.Equal("orders://guide", Assert.Single(await client.ListResourcesAsync(cancellationToken: Token)).Uri);
        Assert.Equal("orders://orders/{number}", Assert.Single(await client.ListResourceTemplatesAsync(cancellationToken: Token)).UriTemplate);
        Assert.Equal("# Orders", await ReadAsync(client, "orders://guide"));
        Assert.Equal("Order A-1 2", await ReadAsync(client, "orders://orders/A-1%202"));
        foreach (var uri in new[] { "orders://orders/B-1", "orders://orders/gone", "orders://nothing" })
        {
            var missing = await Assert.ThrowsAsync<McpProtocolException>(() => ReadAsync(client, uri));
            Assert.Equal(notFound, missing.ErrorCode);
        }

        var prompt = Assert.Single(await client.ListPromptsAsync(cancellationToken: Token)).ProtocolPrompt;
        Assert.Equal([("order_number", true), ("words", false), ("formal", false)], prompt.Arguments!.Select(item => (item.Name, item.Required == true)));
        var messages = await client.GetPromptAsync(
            "summarize-order", new Dictionary<string, object?> { ["order_number"] = "A-1", ["words"] = "20", ["formal"] = "true" }, cancellationToken: Token);
        Assert.Equal(
            ["Summarize order A-1 in 20 words.", "Certainly.", "Go."],
            messages.Messages.Select(message => ((TextContentBlock)message.Content).Text));
        var invalid = await Assert.ThrowsAsync<McpProtocolException>(async () => await client.GetPromptAsync("summarize-order", cancellationToken: Token));
        Assert.Equal(McpErrorCode.InvalidParams, invalid.ErrorCode);
        Assert.Contains("order_number", invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnhandledErrorsStayGenericAndArgumentsStayOutOfTheLogs()
    {
        await using var server = await McpHttpServer.StartAsync();
        await using var client = await server.ConnectAsync("open");

        var failed = await client.CallToolAsync("broken", Arguments("A-PRIVATE"), cancellationToken: Token);
        var resource = await Assert.ThrowsAsync<McpProtocolException>(() => ReadAsync(client, "orders://orders/broken"));
        await client.CallToolAsync("find-order", Arguments("A-PRIVATE"), cancellationToken: Token);
        await Assert.ThrowsAsync<McpProtocolException>(() => ReadAsync(client, "orders://orders/PRIVATE"));

        Assert.True(failed.IsError);
        Assert.DoesNotContain(BrokenTool.Secret, Text(failed), StringComparison.Ordinal);
        Assert.DoesNotContain(BrokenTool.Secret, resource.Message, StringComparison.Ordinal);
        Assert.Equal(McpErrorCode.InternalError, resource.ErrorCode);
        var reports = await server.ReadLogAsync();
        Assert.Contains(BrokenTool.Secret, reports, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE", reports, StringComparison.Ordinal);
        Assert.DoesNotContain(BrokenTool.Secret, server.Logs.Text, StringComparison.Ordinal);
        Assert.Contains("MCP tools/call find-order on server open succeeded", server.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE", server.Logs.Text, StringComparison.Ordinal);
    }

    internal static Dictionary<string, object?> Arguments(string number) => new() { ["order_number"] = number };

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static async Task<string> ReadAsync(McpClient client, string uri) =>
        Assert.IsType<TextResourceContents>(Assert.Single((await client.ReadResourceAsync(new ReadResourceRequestParams { Uri = uri }, Token)).Contents)).Text;
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Mcp.Commands;
using Larasharp.Framework.Mcp.Server;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

public sealed class McpCommandTests
{
    [Fact]
    public async Task ListShowsEveryPrimitive()
    {
        await using var app = McpTestHost.Build();
        var output = await ListAsync(app.Services);
        Assert.Matches(@"staff\W+tool\W+cancel-order\W+orders\.cancel\W+CancelOrderTool", output);
        Assert.Matches(@"partners\W+resource\W+exports://\{number\}\W+orders:export\W+ExportResource", output);
        Assert.Matches(@"open\W+prompt\W+summarize-order\W+SummarizePrompt", output);
    }

    [Fact]
    public async Task ListSaysWhenThereAreNoServers()
    {
        await using var app = McpTestHost.Create(_ => { }).Build();
        Assert.Contains("No MCP servers are registered.", await ListAsync(app.Services), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServeAsksForANameWhenThereAreSeveralServers()
    {
        await using var app = McpTestHost.Build();
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var command = new McpServeCommand(McpServerRegistry.From(app.Services), app.Services);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync(Context(app.Services, writer)));
        Assert.Contains("Name one of the 3 registered MCP servers", error.Message, StringComparison.Ordinal);
    }

    private static async Task<string> ListAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var command = new McpListCommand(McpServerRegistry.From(services), scope.ServiceProvider);
        Assert.Equal(0, await command.ExecuteAsync(Context(scope.ServiceProvider, writer)).ConfigureAwait(false));
        return writer.ToString();
    }

    private static ConsoleContext Context(IServiceProvider services, StringWriter writer) =>
        new(new Arguments(), new ConsoleOutput(writer), new ConsoleInput(TextReader.Null, writer), services, TestContext.Current.CancellationToken);
}

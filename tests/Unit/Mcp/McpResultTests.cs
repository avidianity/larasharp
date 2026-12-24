using Larasharp.Framework.Mcp;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

public sealed class McpResultTests
{
    [Fact]
    public async Task ResultsCarryTheirContent()
    {
        var mixed = McpResult.From(new TextContentBlock { Text = "a" }, new TextContentBlock { Text = "b" });
        Assert.False(mixed.IsError);
        Assert.Equal(2, mixed.Content.Count);
        Assert.Equal(["a", "b"], McpPromptResult.User("a").ThenAssistant("b").Messages.Select(message => ((TextContentBlock)message.Content).Text));
        Assert.Contains("McpResult.Error", Assert.Throws<ArgumentException>(() => new McpStructuredResult<string>(McpResult.Text("a"))).Message, StringComparison.Ordinal);
        Assert.Equal("a", new McpStructuredResult<string>("a").Output);
        Assert.Equal("text/csv", McpContent.Text("a", "text/csv").ToProtocol("notes://a", "text/plain").MimeType);
        Assert.Equal("text/plain", McpContent.Bytes(new byte[] { 1 }).ToProtocol("notes://a", "text/plain").MimeType);

        var request = new McpRequest("docs", null, null, new Dictionary<string, string>());
        Assert.Equal("docs", request.Server);
        Assert.Contains("no variable 'id'", Assert.Throws<ArgumentException>(() => request.Variable("id")).Message, StringComparison.Ordinal);
        await request.ReportProgressAsync(1, cancellationToken: TestContext.Current.CancellationToken);
    }
}

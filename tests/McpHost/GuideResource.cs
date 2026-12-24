using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpResource("orders://guide", "guide", "How orders work.", MimeType = "text/markdown")]
internal sealed class GuideResource : McpResource
{
    protected override Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<McpContent?>(McpContent.Text("# Orders"));
}

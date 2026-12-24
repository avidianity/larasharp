using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpTool("ping", "Answers pong.", ReadOnly = true, OpenWorld = false)]
internal sealed class PingTool : McpTool<McpNoInput>
{
    protected override Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpResult.Text("pong"));
}

using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpTool("export-orders", "Exports orders.", Scopes = ["orders:export"])]
internal sealed class ExportTool : McpTool<McpNoInput>
{
    protected override Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpResult.Text("exported"));
}

using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpTool("broken", "Always fails.")]
internal sealed class BrokenTool : McpTool<FindOrderInput>
{
    public const string Secret = "connection string of the database";

    protected override Task<McpResult> HandleAsync(FindOrderInput input, McpRequest request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException(Secret);
}

using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpTool("receipt", "Draws a receipt.", Destructive = false, Idempotent = true)]
internal sealed class ReceiptTool : McpTool<McpNoInput>
{
    public static readonly byte[] Image = [0x89, 0x50, 0x4E, 0x47];

    protected override Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpResult.Image(Image, "image/png"));
}

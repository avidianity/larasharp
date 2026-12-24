using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpTool("cancel-order", "Cancels an order.", Ability = "orders.cancel")]
internal sealed class CancelOrderTool : McpTool<FindOrderInput>
{
    protected override Task<McpResult> HandleAsync(FindOrderInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpResult.Text($"Canceled {input.OrderNumber}."));
}

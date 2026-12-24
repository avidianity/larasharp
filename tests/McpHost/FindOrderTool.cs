using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpTool("find-order", "Finds one order by its number.", Title = "Find order", ReadOnly = true, OpenWorld = false)]
internal sealed class FindOrderTool : McpStructuredTool<FindOrderInput, FindOrderOutput>
{
    private static readonly string[] Lines = ["Keyboard", "Mouse"];

    protected override Task<McpStructuredResult<FindOrderOutput>> HandleAsync(
        FindOrderInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<McpStructuredResult<FindOrderOutput>>(input.OrderNumber.StartsWith("A-", StringComparison.Ordinal)
            ? new FindOrderOutput(input.OrderNumber, OrderStatus.InTransit, [.. Lines.Take(input.MaxLines ?? 50)])
            : McpResult.Error("No order has this number. Order numbers start with A-."));
}

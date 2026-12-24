using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpResource("orders://orders/{number}", "order", "One order.", MimeType = "text/plain")]
internal sealed class OrderResource : McpResource
{
    protected override Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken) =>
        request.Variable("number") switch
        {
            "broken" => throw new InvalidOperationException(BrokenTool.Secret),
            "gone" => throw HttpException.NotFound(),
            var number when number.StartsWith("A-", StringComparison.Ordinal) => Task.FromResult<McpContent?>(McpContent.Text($"Order {number}")),
            _ => Task.FromResult<McpContent?>(null),
        };
}

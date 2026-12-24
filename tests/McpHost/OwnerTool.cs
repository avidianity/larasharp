using Larasharp.Framework.Mcp;
using System.Security.Claims;

namespace Larasharp.Tests.McpHost;

[McpTool("owner-report", "Reports to the owner.", ReadOnly = true)]
internal sealed class OwnerTool : McpTool<McpNoInput>
{
    protected override ValueTask<bool> AuthorizeAsync(McpRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(request.User?.FindFirstValue(ClaimTypes.NameIdentifier) == "owner");

    protected override Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpResult.Text("All good."));
}

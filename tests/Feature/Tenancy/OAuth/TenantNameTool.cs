using Larasharp.Framework.Mcp;
using Larasharp.Framework.Tenancy.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Feature.Tenancy.OAuth;

[McpTool("tenant-name", "Names the tenant.")]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Dependency injection creates it.")]
internal sealed class TenantNameTool(ITenancy tenancy) : McpTool<McpNoInput>
{
    protected override Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpResult.Text("tool of " + tenancy.Required.Code));
}

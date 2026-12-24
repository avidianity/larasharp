using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpResource("exports://{number}", "export", "One finished export.", Scopes = ["orders:export"])]
internal sealed class ExportResource : McpResource
{
    protected override Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<McpContent?>(McpContent.Bytes(new byte[] { 1, 2, 3 }, "application/octet-stream"));
}

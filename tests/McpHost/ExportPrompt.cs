using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpPrompt("export-plan", "Plans an export.", Scopes = ["orders:export"])]
internal sealed class ExportPrompt : McpPrompt<McpNoInput>
{
    protected override Task<McpPromptResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpPromptResult.User("Plan the export."));
}

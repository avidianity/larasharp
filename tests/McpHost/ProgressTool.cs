using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpTool("import", "Reports progress.")]
internal sealed class ProgressTool(CallJournal journal) : McpTool<McpNoInput>
{
    protected override async Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken)
    {
        await request.ReportProgressAsync(1, 2, "Halfway", cancellationToken).ConfigureAwait(false);
        await request.ReportProgressAsync(2, 2, cancellationToken: cancellationToken).ConfigureAwait(false);
        await journal.ProgressSeen.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        return McpResult.Text("imported");
    }
}

using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpTool("slow", "Waits until the client cancels.")]
internal sealed class SlowTool(CallJournal journal) : McpTool<McpNoInput>
{
    protected override async Task<McpResult> HandleAsync(McpNoInput input, McpRequest request, CancellationToken cancellationToken)
    {
        journal.Started.TrySetResult();
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            journal.Canceled.TrySetResult();
            throw;
        }

        return McpResult.Text("finished");
    }
}

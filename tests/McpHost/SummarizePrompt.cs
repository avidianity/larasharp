using Larasharp.Framework.Mcp;

namespace Larasharp.Tests.McpHost;

[McpPrompt("summarize-order", "Summarizes an order.", Title = "Summarize")]
internal sealed class SummarizePrompt : McpPrompt<SummarizeInput>
{
    protected override Task<McpPromptResult> HandleAsync(SummarizeInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpPromptResult
            .User($"Summarize order {input.OrderNumber} in {input.Words ?? 50} words.")
            .ThenAssistant(input.Formal ? "Certainly." : "Sure!")
            .ThenUser("Go."));
}

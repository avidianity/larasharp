namespace Larasharp.Tests.McpHost;

internal sealed record SummarizeInput(string OrderNumber, int? Words = null, bool Formal = false);

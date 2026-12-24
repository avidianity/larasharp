namespace Larasharp.Tests.McpHost;

internal sealed record FindOrderOutput(string OrderNumber, OrderStatus Status, IReadOnlyList<string> Lines);

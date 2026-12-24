using System.ComponentModel;

namespace Larasharp.Tests.McpHost;

internal sealed record FindOrderInput(
    [property: Description("The order number, such as A-1001.")] string OrderNumber,
    int? MaxLines = null);

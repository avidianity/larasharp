using Larasharp.Framework.Mcp.Server;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

public sealed class McpSchemaTests
{
    [Fact]
    public async Task InputSchemasCombineTypesDescriptionsAndValidationRules()
    {
        await using var app = McpTestHost.Build();
        var tool = Describe(app.Services, "find-order");
        AssertJson(
            """
            {
              "type": "object",
              "properties": {
                "order_number": { "type": "string", "description": "The order number, such as A-1001.", "minLength": 1, "maxLength": 10 },
                "max_lines": { "type": ["null", "integer"], "minimum": 1, "maximum": 50, "default": null }
              },
              "required": ["order_number"],
              "additionalProperties": false
            }
            """,
            tool.InputSchema);
        AssertJson(
            """
            {
              "type": "object",
              "properties": {
                "order_number": { "type": "string" },
                "status": { "enum": ["open", "in_transit"] },
                "lines": { "type": "array", "items": { "type": "string" } }
              },
              "required": ["order_number", "status", "lines"],
              "additionalProperties": false
            }
            """,
            tool.OutputSchema!.Value);
        AssertJson("""{"type":"object","properties":{},"additionalProperties":false}""", Describe(app.Services, "ping").InputSchema);
    }

    [Fact]
    public async Task AnnotationsDescribeTheToolsBehavior()
    {
        await using var app = McpTestHost.Build();
        var find = Describe(app.Services, "find-order").Annotations!;
        Assert.Equal((true, false, true, false), (find.ReadOnlyHint, find.DestructiveHint, find.IdempotentHint, find.OpenWorldHint));
        var broken = Describe(app.Services, "broken").Annotations!;
        Assert.Equal((false, true, false, true), (broken.ReadOnlyHint, broken.DestructiveHint, broken.IdempotentHint, broken.OpenWorldHint));
        var receipt = Describe(app.Services, "receipt").Annotations!;
        Assert.Equal((false, false, true, true), (receipt.ReadOnlyHint, receipt.DestructiveHint, receipt.IdempotentHint, receipt.OpenWorldHint));
    }

    private static Tool Describe(IServiceProvider services, string name)
    {
        using var scope = services.CreateScope();
        return McpServerRegistry.From(services).Get("open").Catalog(scope.ServiceProvider).Tools[name];
    }

    private static void AssertJson(string expected, JsonElement actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual.GetRawText())), actual.GetRawText());
}

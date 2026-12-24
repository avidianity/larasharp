using FluentValidation;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Testing;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Testing;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Checks that schemas say exactly what the binder accepts and what the serializer writes.</summary>
public sealed class McpSchemaShapeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PropertiesOfAnyTypeHaveAnObjectSchema()
    {
        await using var app = Build(server => server.Tool<McpShapes.AnyTool>());
        var client = app.Services.Mcp("shapes");
        var tool = Assert.Single(await client.ListToolsAsync(Token));
        AssertJson(
            """
            {
              "filter": {},
              "extra": { "description": "Anything." },
              "named": { "type": ["null", "object"] },
              "listed": { "type": ["null", "array"] }
            }
            """,
            tool.InputSchema.GetProperty("properties"));
        AssertJson("""{ "value": {}, "extra": {} }""", tool.OutputSchema!.Value.GetProperty("properties"));
        (await client.CallToolAsync("any", """{"filter":[1],"extra":{"a":null}}""", Token)).AssertStructured("""{"value":[1],"extra":{"a":null}}""");
    }

    [Fact]
    public void ASchemaTheReaderCannotReadIsRefused()
    {
        var schema = JsonNode.Parse("""{"type":"object","properties":{"any":true}}""")!.AsObject();
        var error = Assert.Throws<InvalidOperationException>(() => ValidationSchemaRules.Apply(schema, new InlineValidator<object>()));
        Assert.Contains("could not be read", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ignoring")]
    [InlineData("global")]
    public async Task ResultsContainEveryRequiredOutputField(string name)
    {
        await using var app = Build(server => server
            .Json(McpGlobalIgnoreJson.Default).Tool<McpShapes.IgnoringTool>().Tool<McpShapes.GlobalTool>());
        var client = app.Services.Mcp("shapes");
        var tool = (await client.ListToolsAsync(Token)).Single(tool => tool.Name == name);
        var result = (await client.CallToolAsync(name, cancellationToken: Token)).AssertOk();
        AssertRequiredFields(tool.OutputSchema!.Value, result.Structured!.Value);
    }

    [Fact]
    public async Task OnlyConditionallyIgnoredOutputFieldsAreOptional()
    {
        await using var app = Build(server => server.Tool<McpShapes.IgnoringTool>());
        var schema = Assert.Single(await app.Services.Mcp("shapes").ListToolsAsync(Token)).OutputSchema!.Value;
        AssertJson("""["first","others"]""", schema.GetProperty("required"));
        var properties = schema.GetProperty("properties");
        AssertJson("""["name","kept"]""", properties.GetProperty("first").GetProperty("required"));
        AssertJson("""["name","kept"]""", properties.GetProperty("others").GetProperty("items").GetProperty("required"));
    }

    [Fact]
    public async Task NestedInputFieldsAreRequiredOnlyWhenTheBinderOrARuleNeedsThem()
    {
        await using var app = Build(server => server.Tool<McpShapes.NestedTool>());
        var client = app.Services.Mcp("shapes");
        var schema = Assert.Single(await client.ListToolsAsync(Token)).InputSchema;
        AssertJson("""["title"]""", schema.GetProperty("required"));
        var properties = schema.GetProperty("properties");
        Assert.False(properties.GetProperty("home").TryGetProperty("required", out _));
        Assert.False(properties.GetProperty("others").GetProperty("items").TryGetProperty("required", out _));
        AssertJson("""["city"]""", properties.GetProperty("billing").GetProperty("required"));

        (await client.CallToolAsync("nested", """{"title":"a","home":{}}""", Token)).AssertOk().AssertSee("priority 0, city '', floor 0");
        (await client.CallToolAsync("nested", """{"title":"a","billing":{}}""", Token)).AssertError();
        (await client.CallToolAsync("nested", "{}", Token)).AssertError().AssertSee("title: ");
    }

    private static TestApplication Build(Action<McpServerBuilder> configure) => McpTestHost
        .Create(services => services
            .AddSingleton<IValidator<McpShapes.AnyInput>, McpShapes.AnyInputValidator>()
            .AddSingleton<IValidator<McpShapes.NestedInput>, McpShapes.NestedInputValidator>()
            .AddMcpServer("shapes", server => configure(server.Json(McpShapesJson.Default))))
        .Build();

    private static void AssertRequiredFields(JsonElement schema, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                AssertRequiredFields(schema.GetProperty("items"), item);
        }

        if (value.ValueKind != JsonValueKind.Object)
            return;
        if (schema.TryGetProperty("required", out var required))
            Assert.All(required.EnumerateArray(), name => Assert.True(value.TryGetProperty(name.GetString()!, out _), $"{name} is missing in {value}"));
        foreach (var property in value.EnumerateObject())
            AssertRequiredFields(schema.GetProperty("properties").GetProperty(property.Name), property.Value);
    }

    private static void AssertJson(string expected, JsonElement actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual.GetRawText())), actual.GetRawText());
}

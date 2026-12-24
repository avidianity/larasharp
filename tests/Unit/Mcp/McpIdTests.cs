using FluentValidation;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Testing;
using Larasharp.Framework.Testing;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Checks that ULIDs and typed IDs have an exact schema and that clients can only send valid ones.</summary>
public sealed class McpIdTests
{
    private const string UlidText = "01arz3ndektsv4rrffq69g5fav";
    private const string EntityText = "0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10";
    private const string UlidShape = "\"minLength\":26,\"maxLength\":26,\"pattern\":\"^[0-7][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{25}$\"";
    private const string Id = $$"""{"type":"string",{{UlidShape}}}""";
    private const string OptionalId = $$"""{"type":["null","string"],{{UlidShape}}}""";
    private const string Properties =
        $$$"""
        {
          "parent": {{{OptionalId}}},
          "order": {{{Id}}},
          "previous": {{{OptionalId}}},
          "entity": { "type": "string", "format": "uuid" },
          "legacy": { "type": "integer", "format": "int32", "minimum": -2147483648, "maximum": 2147483647 },
          "lines": { "type": "array", "items": {{{Id}}} },
          "related": { "type": "array", "items": {{{Id}}} },
          "named": { "type": "object", "additionalProperties": {{{OptionalId}}} }
        }
        """;

    private const string Valid =
        $$"""
        {
          "batch": "{{UlidText}}", "parent": null, "order": "{{UlidText}}", "previous": "{{UlidText}}", "entity": "{{EntityText}}",
          "legacy": 7, "lines": ["{{UlidText}}"], "related": ["{{UlidText}}"], "named": { "a": "{{UlidText}}", "b": null }
        }
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SchemasDescribeTheExactText()
    {
        await using var app = Build();
        var tool = Assert.Single(await app.Services.Mcp("ids").ListToolsAsync(Token));
        AssertProperties($$"""{"type":"string","description":"The batch.",{{UlidShape}}}""", tool.InputSchema);
        AssertProperties(Id, tool.OutputSchema!.Value);
    }

    [Fact]
    public async Task ValidIdsReachTheToolAndComeBack()
    {
        await using var app = Build();
        var client = app.Services.Mcp("ids");
        (await client.CallToolAsync("ids", Valid, Token)).AssertStructured(Valid);
        var upper = Valid.Replace("\"batch\": \"" + UlidText, "\"batch\": \"" + UlidText.ToUpperInvariant(), StringComparison.Ordinal);
        (await client.CallToolAsync("ids", upper, Token)).AssertStructured(Valid);
    }

    [Theory]
    [InlineData("batch", "\"not-an-id\"")]
    [InlineData("batch", "\"81arz3ndektsv4rrffq69g5fav\"")]
    [InlineData("batch", "7")]
    [InlineData("batch", "null")]
    [InlineData("parent", "\"\"")]
    [InlineData("order", "\"01arz3ndektsv4rrffq69g5fa\"")]
    [InlineData("order", "null")]
    [InlineData("previous", "\"01arz3ndektsv4rrffq69g5fau\"")]
    [InlineData("entity", "\"0195c8e0-5c4a-4f2a-8b1d-4f6a9c3e2b10\"")]
    [InlineData("legacy", "\"7\"")]
    [InlineData("legacy", "2147483648")]
    [InlineData("lines", "[\"bad\"]")]
    [InlineData("related", "[\"bad\"]")]
    [InlineData("named", "{\"a\":\"bad\"}")]
    public async Task InvalidIdsAreRefusedByName(string field, string value)
    {
        await using var app = Build();
        var arguments = JsonNode.Parse(Valid)!.AsObject();
        arguments[field] = JsonNode.Parse(value);
        (await app.Services.Mcp("ids").CallToolAsync("ids", arguments.ToJsonString(), Token)).AssertError().AssertSee(field);
    }

    [Fact]
    public async Task PromptsReadIdsFromText()
    {
        await using var app = Build();
        var client = app.Services.Mcp("ids");
        var arguments = JsonNode.Parse($$"""{"batch":"{{UlidText}}","order":"{{UlidText}}","entity":"{{EntityText}}","legacy":"7"}""")!.AsObject();
        (await client.GetPromptAsync("ids", arguments.ToJsonString(), Token)).AssertOk().AssertSee($"{UlidText} {UlidText} {EntityText} 7");
        foreach (var name in new[] { "batch", "order", "entity", "legacy" })
        {
            var wrong = arguments.DeepClone();
            wrong[name] = "x";
            (await client.GetPromptAsync("ids", wrong.ToJsonString(), Token)).AssertRefused().AssertSee(name);
        }
    }

    [Theory]
    [InlineData($"batches://{UlidText}", $"batch {UlidText}")]
    [InlineData($"orders://{UlidText}/7", $"order {UlidText} line 7")]
    public async Task ResourceVariablesBindToIds(string address, string expected)
    {
        await using var app = Build();
        (await app.Services.Mcp("ids").ReadResourceAsync(address, Token)).AssertOk().AssertSee(expected);
    }

    [Theory]
    [InlineData("batches://nope")]
    [InlineData("batches://81arz3ndektsv4rrffq69g5fav")]
    [InlineData($"orders://nope/7")]
    [InlineData($"orders://{UlidText}/seven")]
    public async Task AnAddressWithAnInvalidIdIsNotFound(string address)
    {
        await using var app = Build();
        var client = app.Services.Mcp("ids");
        var result = (await client.ReadResourceAsync(address, Token)).AssertRefused();
        Assert.Equal((await client.ReadResourceAsync("missing://a", Token)).Text, result.Text);
        Assert.Null(result.Exception);
    }

    private static TestApplication Build() => McpTestHost.Create(services => services
        .AddSingleton<IValidator<McpIds.Input>, McpIds.InputValidator>()
        .AddSingleton<IValidator<McpIds.Arguments>, McpIds.ArgumentsValidator>()
        .AddMcpServer("ids", server => server
            .Json(McpIdsJson.Default)
            .Tool<McpIds.IdTool>()
            .Prompt<McpIds.IdPrompt>()
            .Resource<McpIds.BatchResource>()
            .Resource<McpIds.LineResource>())).Build();

    private static void AssertProperties(string batch, JsonElement schema)
    {
        var expected = JsonNode.Parse(Properties)!.AsObject();
        expected["batch"] = JsonNode.Parse(batch);
        var actual = JsonNode.Parse(schema.GetProperty("properties").GetRawText())!.AsObject();
        foreach (var (name, value) in expected)
            Assert.True(JsonNode.DeepEquals(value, actual[name]), $"{name}: {actual[name]?.ToJsonString()}");
        Assert.Equal(expected.Count, actual.Count);
    }
}

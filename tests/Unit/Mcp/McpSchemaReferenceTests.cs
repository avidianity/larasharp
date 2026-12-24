using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Mcp.Schema;
using Larasharp.Framework.Validation;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Checks that a type may appear several times, and that only a type inside itself is refused.</summary>
public sealed class McpSchemaReferenceTests
{
    private const string Address = """{"type":"object","properties":{"city":{"type":"string"},"floor":{"type":"integer"}},"additionalProperties":false}""";
    private const string TwoLists =
        $$$"""{"type":"object","properties":{"added":{"type":"array","items":{{{Address}}}},"removed":{"type":"array","items":{{{Address}}}}},"additionalProperties":false}""";

    public McpSchemaReferenceTests() => ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));

    [Fact]
    public void TwoListsOfOneTypeEachDescribeTheirItems() => AssertJson(TwoLists, Input<McpRepeats.TwoLists>());

    [Fact]
    public void AThirdUseKeepsItsOwnNullability() => AssertJson(
        $$$"""
        {
          "added": { "type": "array", "items": {{{Address}}} },
          "removed": { "type": "array", "items": {{{Address}}} },
          "kept": { "type": ["null", "array"], "items": {{{Address}}} }
        }
        """,
        Input<McpRepeats.ThreeUses>().GetProperty("properties"));

    [Fact]
    public void DictionariesOfOneTypeEachDescribeTheirValues() => AssertJson(
        $$$"""
        {
          "homes": { "type": "object", "additionalProperties": {{{Address}}} },
          "offices": { "type": "object", "additionalProperties": {{{Address}}} },
          "regions": { "type": "object", "additionalProperties": { "type": "object", "additionalProperties": {{{Address}}} } }
        }
        """,
        Input<McpRepeats.Maps>().GetProperty("properties"));

    [Fact]
    public void ReferencesInsideACopyAndEscapedNamesAreFollowed() => AssertJson(
        $$$"""{ "a/b~c% é": {{{TwoLists}}}, "second": {{{TwoLists}}} }""",
        Input<McpRepeats.Nested>().GetProperty("properties"));

    [Fact]
    public void ATypeInsideItselfIsRefused()
    {
        AssertRecursive<McpRepeats.Folder>();
        AssertRecursive<McpRepeats.Shelf>();
    }

    [Fact]
    public void TypesInsideEachOtherAreRefused()
    {
        AssertRecursive<McpRepeats.Author>();
        AssertRecursive<McpRepeats.Book>();
    }

    [Fact]
    public void AReferenceWithoutATargetIsRefused()
    {
        var schema = JsonNode.Parse("""{"properties":{"a":{"$ref":"#/properties/b"}}}""")!.AsObject();
        var error = Assert.Throws<InvalidOperationException>(() => McpSchemaReferences.Inline(schema, "Broken"));
        Assert.Contains("'#/properties/b'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PolymorphicTargetsAndPropertiesNamedLikeAReferenceAreCopied()
    {
        var schema = JsonNode.Parse(
            """{"properties":{"$ref":{"type":"string"},"a":{"anyOf":[{"type":"null"},{"type":"integer"}]},"b":{"$ref":"#/properties/a/anyOf/1","description":"B."}}}""")!
            .AsObject();
        AssertJson(
            """{"properties":{"$ref":{"type":"string"},"a":{"anyOf":[{"type":"null"},{"type":"integer"}]},"b":{"type":"integer","description":"B."}}}""",
            McpTypes.Element(McpSchemaReferences.Inline(schema, "Shapes")));
    }

    [Fact]
    public void AValidatorThatIsUsedTwiceBoundsBothLists()
    {
        var address = new InlineValidator<McpRepeats.Address>();
        address.RuleFor(item => item.City).NotNull().MaximumLength(20);
        var validator = new InlineValidator<McpRepeats.TwoLists>();
        validator.RuleForEach(input => input.Added).SetValidator(address);
        validator.RuleForEach(input => input.Removed).SetValidator(address);
        validator.RuleFor(input => input.Added).NotNull();

        var schema = Input(validator);
        AssertJson("""["added"]""", schema.GetProperty("required"));
        foreach (var name in new[] { "added", "removed" })
        {
            var items = schema.GetProperty("properties").GetProperty(name).GetProperty("items");
            AssertJson("""["city"]""", items.GetProperty("required"));
            Assert.Equal(20, items.GetProperty("properties").GetProperty("city").GetProperty("maxLength").GetInt32());
        }
    }

    [Fact]
    public void OutputSchemasMayRepeatAndContainATypeAndEveryReferenceHasATarget()
    {
        AssertReferencesResolve<McpRepeats.Nested>();
        AssertReferencesResolve<McpRepeats.Maps>();
        AssertReferencesResolve<McpRepeats.Author>();
    }

    [Fact]
    public void OutputTypesWithExtensionDataAllowMoreProperties()
    {
        var schema = Output<McpRepeats.ExtendedOutput>();
        Assert.False(schema.TryGetProperty("additionalProperties", out _));
        var properties = schema.GetProperty("properties");
        AssertOpen(properties.GetProperty("one"));
        AssertOpen(properties.GetProperty("many").GetProperty("items"));
        AssertOpen(properties.GetProperty("named").GetProperty("additionalProperties"));
        AssertOpen(properties.GetProperty("value"));
        Assert.False(properties.GetProperty("plain").GetProperty("additionalProperties").GetBoolean());

        void AssertOpen(JsonElement part)
        {
            var target = JsonNode.Parse(schema.GetRawText())!.AsObject();
            var value = part.TryGetProperty("$ref", out var pointer) ? McpTypes.Element(McpSchemaReferences.Target(target, pointer.GetString()!)) : part;
            Assert.True(value.TryGetProperty("properties", out _), value.GetRawText());
            Assert.False(value.TryGetProperty("additionalProperties", out _), value.GetRawText());
        }
    }

    private static void AssertRecursive<T>()
        where T : class =>
        Assert.Contains($"{typeof(T).Name} is recursive", Assert.Throws<InvalidOperationException>(() => Input<T>()).Message, StringComparison.Ordinal);

    private static void AssertReferencesResolve<T>()
    {
        var schema = JsonNode.Parse(Output<T>().GetRawText())!.AsObject();
        var pointers = References(schema).ToArray();
        Assert.NotEmpty(pointers);
        Assert.All(pointers, pointer => Assert.NotNull(McpSchemaReferences.Target(schema, pointer)));
    }

    private static IEnumerable<string> References(JsonNode? node) => node switch
    {
        JsonObject item => item.SelectMany(part => part is { Key: "$ref", Value: JsonValue pointer } ? [pointer.GetValue<string>()] : References(part.Value)),
        JsonArray items => items.SelectMany(References),
        _ => [],
    };

    private static JsonElement Output<T>() => new McpTypes([McpRepeatsJson.Default]).OutputSchema<T>();

    private static JsonElement Input<T>(IValidator<T>? validator = null)
        where T : class
    {
        using var services = new ServiceCollection().AddSingleton(validator ?? new InlineValidator<T>()).BuildServiceProvider();
        return McpInputSchema.Create<T>(new McpTypes([McpRepeatsJson.Default]), services);
    }

    private static void AssertJson(string expected, JsonElement actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual.GetRawText())), actual.GetRawText());
}

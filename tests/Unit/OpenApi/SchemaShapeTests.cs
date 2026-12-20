using Larasharp.Framework.OpenApi;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.OpenApi;

public sealed class SchemaShapeTests
{
    [Fact]
    public void CanonicalOrderingPreservesNullValuesAndArrayPositions()
    {
        var node = JsonNode.Parse("""
            {"tags":[{"name":"z"},{}],"required":["b",null,"a"],"default":null,"enum":["z",null,"a"]}
            """);
        Assert.Equal("""
            {"default":null,"enum":["z",null,"a"],"required":[null,"a","b"],"tags":[{},{"name":"z"}]}
            """, Contract.Canonical(node!).ToJsonString());
    }

    [Theory]
    [InlineData("anyOf")]
    [InlineData("oneOf")]
    public void NullableWrapperRetainsBoundsAndBothTypes(string keyword)
    {
        var node = new JsonObject { [keyword] = JsonNode.Parse("""[{"type":"null"},{"type":"string","maxLength":8}]""") };
        var schema = Assert.IsType<ContractSchema>(ContractSchema.View([], node));
        Assert.Contains("null", schema.Types);
        Assert.Contains("string", schema.Types);
        Assert.Equal(8, schema.Number("maxLength"));
    }

    [Theory]
    [InlineData("""[{"type":"string"},{"type":"integer"}]""")]
    [InlineData("""[{"type":"null"},null]""")]
    [InlineData("""[{"type":"null"},{"$ref":"#/components/schemas/Absent"},{}]""")]
    public void AmbiguousOrIncompleteUnionStaysIntact(string members)
    {
        var node = new JsonObject { ["oneOf"] = JsonNode.Parse(members) };
        var schema = Assert.IsType<ContractSchema>(ContractSchema.View([], node));
        Assert.Same(node, schema.Value);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"components":{}}""")]
    [InlineData("""{"components":{"schemas":{}}}""")]
    public void UnresolvedReferencesKeepTheirNameWithoutInventingConstraints(string document)
    {
        var reference = JsonNode.Parse("""{"$ref":"#/components/schemas/Missing"}""");
        var schema = Assert.IsType<ContractSchema>(ContractSchema.View(JsonNode.Parse(document)!.AsObject(), reference));
        Assert.Equal("Missing", schema.Reference);
        Assert.Empty(schema.Types);
    }

    [Fact]
    public void NumericBoundsRequireBothEndsAndIgnoreInvalidValues()
    {
        var document = JsonNode.Parse("""
            {"paths":{"/items":{"get":{"parameters":[
              {"name":"price","in":"query","schema":{"type":"number","minimum":0,"maximum":"unknown"}},
              {"name":"weight","in":"query","schema":{"type":"number","exclusiveMinimum":0,"exclusiveMaximum":50}}
            ]}}}}
            """);
        var issue = Assert.Single(ContractBounds.Check(document!.AsObject()));
        Assert.Equal(new ContractIssue("GET /items query price", ContractIssueKinds.Unbounded), issue);
    }

    [Fact]
    public void MissingPathsAndEmptyPathEntriesExposeNoOperations()
    {
        Assert.Empty(ContractSchema.Operations([]));
        Assert.Empty(ContractSchema.Operations(new JsonObject { ["paths"] = new JsonObject { ["/items"] = null } }));
    }
}

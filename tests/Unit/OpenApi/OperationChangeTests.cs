using Larasharp.Framework.OpenApi;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.OpenApi;

public sealed class OperationChangeTests
{
    [Fact]
    public void RemovedOperationInputsAndResponsesAreReportedSeparately()
    {
        var released = Document("""
            {
              "parameters":[{"in":"query","name":"sort"}],
              "requestBody":{"content":{"application/json":{}}},
              "responses":{"204":{"description":"Done"}}
            }
            """);
        var issues = ContractComparison.Compare(released, Document("{}"));
        Assert.Contains(new ContractIssue("POST /items query sort", ContractIssueKinds.Removed), issues);
        Assert.Contains(new ContractIssue("POST /items body", ContractIssueKinds.Removed), issues);
        Assert.Contains(new ContractIssue("POST /items response 204", ContractIssueKinds.Removed), issues);
    }

    [Fact]
    public void OnlyNewRequirementsBreakExistingCalls()
    {
        var released = Document("""{"parameters":[{"in":"header","name":"X-Id","required":true}]}""");
        var current = Document("""
            {"parameters":[
              {"in":"header","name":"X-Id","required":true},
              {"in":"query","name":"limit","required":true}
            ]}
            """);
        var issue = Assert.Single(ContractComparison.Compare(released, current));
        Assert.Equal(new ContractIssue("POST /items query limit", ContractIssueKinds.NewlyRequired), issue);
    }

    [Theory]
    [InlineData("{}", """{"schema":{"type":"string"}}""", ContractIssueKinds.Tightened)]
    [InlineData("""{"schema":{"enum":[null,"a"]}}""", """{"schema":{"enum":["a"]}}""", ContractIssueKinds.Tightened)]
    [InlineData("""{"schema":{"type":"string"}}""", """{"schema":{"type":"integer"}}""", ContractIssueKinds.TypeChanged)]
    public void TextInputChangesNameTheMediaType(string before, string after, string kind)
    {
        var issue = Assert.Single(ContractComparison.Compare(TextBody(before), TextBody(after)));
        Assert.Equal(new ContractIssue("POST /items body text/plain", kind), issue);
    }

    [Fact]
    public void RecursiveReferencesStillCheckSiblingFields()
    {
        var document = Document("""
            {"requestBody":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Node"}}}}}
            """);
        document["components"] = JsonNode.Parse("""
            {"schemas":{"Node":{"properties":{
              "child":{"$ref":"#/components/schemas/Node"},
              "label":{"type":"string"}
            }}}}
            """);
        var current = document.DeepClone().AsObject();
        current["components"]!["schemas"]!["Node"]!["properties"]!["label"] = null;
        var issue = Assert.Single(ContractComparison.Compare(document, current));
        Assert.Equal(new ContractIssue("POST /items body.label", ContractIssueKinds.Removed), issue);
    }

    private static JsonObject TextBody(string media) =>
        Document("""{"requestBody":{"content":{"text/plain":""" + media + "}}}");

    private static JsonObject Document(string operation) =>
        new() { ["paths"] = new JsonObject { ["/items"] = new JsonObject { ["post"] = JsonNode.Parse(operation) } } };
}

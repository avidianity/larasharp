using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Feature.OpenApi;

public sealed class LaravelValidatorSchemaTests
{
    [Fact]
    public async Task LaravelValidatorProjectsExactOpenApi31Schema()
    {
        var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(LaravelSchemaController))(services);
                services.AddTransient(_ => new LaravelSchemaController());
                services.AddRequestValidator(new LaravelRulesValidator());
            },
        });
        await using var lifetime = app.ConfigureAwait(true);
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation).ConfigureAwait(true);

        var schema = contract["components"]!["schemas"]!["LaravelRulesInput"]!;
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());

        var required = schema["required"]!.AsArray().Select(item => item!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(["code", "count", "email", "items", "name", "role", "score", "status", "tags"], required.Order(StringComparer.Ordinal));

        var props = schema["properties"]!;
        AssertString(props["email"]!, "format", "email");
        AssertInt(props["email"]!, "maxLength", 255);
        AssertBounds(props["name"]!, "minLength", 2, "maxLength", 50);
        AssertBounds(props["count"]!, "minimum", 1, "maximum", 100);
        Assert.Equal(0.5m, ContractSchema.View(contract, props["score"])!.Number("minimum"));
        Assert.Equal(9.5m, ContractSchema.View(contract, props["score"])!.Number("maximum"));
        AssertBounds(props["tags"]!, "minItems", 1, "maxItems", 5);
        AssertBounds(props["tags"]!["items"]!, "minLength", 2, "maxLength", 20);
        AssertBounds(props["items"]!, "minItems", 1, "maxItems", 50);
        var itemSchema = ContractSchema.View(contract, props["items"]!["items"]!)!;
        Assert.False(itemSchema.Value["additionalProperties"]!.GetValue<bool>());
        AssertBounds(itemSchema.Properties!["sku"]!, "minLength", 1, "maxLength", 40);
        AssertBounds(itemSchema.Properties!["quantity"]!, "minimum", 1, "maximum", 100);
        AssertString(props["code"]!, "pattern", @"^[A-Z]{2}-\d+$");
        AssertEnum(props["role"]!, ["admin", "editor"]);
        AssertEnum(props["status"]!, ["in_progress", "pending_review"]);
        AssertBounds(props["note"]!, "minLength", 3, "maxLength", 120);

        var sample = new LaravelSchemaController.LaravelRulesInput(
            "ada@example.com", "Ada", 10, 5.5, ["tag"], [new("SKU-1", 2)], "AB-12", "admin", "in_progress", PatchFields.Set("ok"));
        Assert.Equal("ada@example.com", sample.Email);
        Assert.Equal("SKU-1", sample.Items[0].Sku);
        Assert.Equal(2, sample.Items[0].Quantity);
    }

    private static void AssertInt(JsonNode node, string key, int expected) =>
        Assert.Equal(expected, node[key]?.GetValue<int>());

    private static void AssertString(JsonNode node, string key, string expected) =>
        Assert.Equal(expected, node[key]?.GetValue<string>());

    private static void AssertBounds(JsonNode node, string minKey, int min, string maxKey, int max)
    {
        AssertInt(node, minKey, min);
        AssertInt(node, maxKey, max);
    }

    private static void AssertEnum(JsonNode node, string[] expected) =>
        Assert.Equal(expected, node["enum"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray());

    private sealed class LaravelRulesValidator : Validator<LaravelSchemaController.LaravelRulesInput>
    {
        protected override void Rules(RuleBuilder<LaravelSchemaController.LaravelRulesInput> rules) =>
            rules.Field(x => x.Email, "required|email|max:255")
                .Field(x => x.Name, "required|min:2|max:50")
                .Field(x => x.Count, "required|between:1,100")
                .Field(x => x.Score, "required|min:0.5|max:9.5")
                .Field(x => x.Tags, "required|min:1|max:5")
                .Each(x => x.Tags, "required|min:2|max:20")
                .Field(x => x.Items, "required|min:1|max:50")
                .Each(x => x.Items, item => item
                    .Field(i => i.Sku, "required|alpha_dash|max:40")
                    .Field(i => i.Quantity, "required|between:1,100"))
                .Field(x => x.Code, @"required|regex:/^[A-Z]{2}-\d+$/")
                .Field(x => x.Role, "required|in:admin,editor")
                .Field(x => x.Status, [Rule.Required(), Rule.Enum<LaravelSchemaController.LaravelStatus>()])
                .Patch(x => x.Note, "min:3|max:120");
    }
}

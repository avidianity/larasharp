using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Feature.OpenApi;

public sealed class UlidSchemaTests
{
    private const string ExpectedPattern = "^[0-7][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{25}$";

    [Fact]
    public async Task UlidTypeAndValidationRuleProduceBoundedOpenApiSchema()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            OpenApi = TestRoutes.Settings,
            Services = static services =>
            {
                TestRoutes.Controllers(typeof(UlidContractController))(services);
                services.AddTransient(_ => new UlidContractController());
                services.AddRequestValidator(new UlidContractValidator());
                services.AddRequestValidator(new FluentValidation.InlineValidator<UlidContractController.UlidFilterQuery>());
            },
        });

        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation).ConfigureAwait(true);

        var op = contract["paths"]!["/ulid-contract/{id}"]!["post"]!;
        var parameters = op["parameters"]!.AsArray();
        AssertUlidSchema(contract, FindParam(parameters, "after_id")["schema"]!, nullable: false);
        AssertUlidSchema(contract, FindParam(parameters, "X-Order")["schema"]!, nullable: false);
        AssertUlidSchema(contract, FindParam(parameters, "from_id")["schema"]!, nullable: false);
        AssertUlidSchema(contract, FindParam(parameters, "ToId")["schema"]!, nullable: false);

        var typedOp = contract["paths"]!["/ulid-contract/typed/{ulidId}/{entityId}"]!["get"]!;
        var typedParams = typedOp["parameters"]!.AsArray();
        AssertUlidSchema(contract, FindParam(typedParams, "ulidId")["schema"]!, nullable: false);
        AssertUlidSchema(contract, FindParam(typedParams, "cursor_ulid")["schema"]!, nullable: false);
        AssertUuidSchema(contract, FindParam(typedParams, "entityId")["schema"]!);
        AssertUuidSchema(contract, FindParam(typedParams, "cursor_entity")["schema"]!);

        Assert.Empty(ContractBounds.Check(contract));

        var props = contract["components"]!["schemas"]!["UlidContractInput"]!["properties"]!;
        AssertUlidSchema(contract, props["id"]!, nullable: false);
        AssertUlidSchema(contract, props["optional_id"]!, nullable: true);
        AssertUlidSchema(contract, props["patch_id"]!, nullable: false);
        AssertUlidSchema(contract, props["text_ulid"]!, nullable: false);
        AssertUlidSchema(contract, props["typed_ulid"]!, nullable: false);
        AssertUuidSchema(contract, props["typed_entity"]!);

        var sample = new UlidContractController.UlidContractInput(
            Ulid.New(), null, PatchFields.Set(Ulid.New()), Ulid.New().ToString(),
            UlidId<UlidContractController.OrderTag>.New(), EntityId<UlidContractController.OrderTag>.New());
        var filterSample = new UlidContractController.UlidFilterQuery(Ulid.New(), null);
        Assert.Equal(26, sample.TextUlid.Length);
        Assert.NotNull(filterSample.FromId);
    }

    private static JsonNode FindParam(JsonArray parameters, string name) =>
        parameters.Single(p => string.Equals(p!["name"]?.GetValue<string>(), name, StringComparison.Ordinal))!;

    private static void AssertUlidSchema(JsonObject document, JsonNode node, bool nullable)
    {
        var view = ContractSchema.View(document, node)!;
        Assert.Contains("string", view.Types);
        if (nullable)
            Assert.Contains("null", view.Types);
        else
            Assert.DoesNotContain("null", view.Types);
        Assert.Equal(26m, view.Number("minLength"));
        Assert.Equal(26m, view.Number("maxLength"));
        Assert.Equal(ExpectedPattern, view.Text("pattern"));
    }

    private static void AssertUuidSchema(JsonObject document, JsonNode node)
    {
        var view = ContractSchema.View(document, node)!;
        Assert.Contains("string", view.Types);
        Assert.Equal("uuid", view.Text("format"));
    }

    private sealed class UlidContractValidator : Validator<UlidContractController.UlidContractInput>
    {
        protected override void Rules(RuleBuilder<UlidContractController.UlidContractInput> rules)
        {
            rules.Field(x => x.Id, [Rule.Required()]);
            rules.Patch(x => x.PatchId, [Rule.Required()]);
            rules.Field(x => x.TextUlid, [Rule.Required(), Rule.Ulid()]);
            rules.Field(x => x.TypedUlid, [Rule.Required()]);
            rules.Field(x => x.TypedEntity, [Rule.Required()]);
        }
    }
}

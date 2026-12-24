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
            },
        });

        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation).ConfigureAwait(true);

        var op = contract["paths"]!["/ulid-contract/{id}"]!["post"]!;
        var queryParam = op["parameters"]!.AsArray().Single(p => p!["name"]?.GetValue<string>() == "after")!;
        AssertUlidSchema(contract, queryParam["schema"]!, nullable: false);

        Assert.Empty(ContractBounds.Check(contract));

        var props = contract["components"]!["schemas"]!["UlidContractInput"]!["properties"]!;
        AssertUlidSchema(contract, props["id"]!, nullable: false);
        AssertUlidSchema(contract, props["optional_id"]!, nullable: true);
        AssertUlidSchema(contract, props["patch_id"]!, nullable: false);
        AssertUlidSchema(contract, props["text_ulid"]!, nullable: false);

        var sample = new UlidContractController.UlidContractInput(Ulid.New(), null, PatchFields.Set(Ulid.New()), Ulid.New().ToString());
        Assert.Equal(26, sample.TextUlid.Length);
    }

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

    private sealed class UlidContractValidator : Validator<UlidContractController.UlidContractInput>
    {
        protected override void Rules(RuleBuilder<UlidContractController.UlidContractInput> rules) =>
            rules.Field(x => x.Id, "required")
                .Patch(x => x.PatchId, "required")
                .Field(x => x.TextUlid, "required|ulid");
    }
}

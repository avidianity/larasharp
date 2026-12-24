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
                services.AddRequestValidator(new FluentValidation.InlineValidator<Ulid[]>());
                services.AddRequestValidator(new FluentValidation.InlineValidator<List<UlidId<UlidContractController.OrderTag>>>());
            },
        });

        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation).ConfigureAwait(true);

        var op = contract["paths"]!["/ulid-contract/{id}"]!["post"]!;
        var parameters = op["parameters"]!.AsArray();
        AssertUlidSchema(contract, FindParam(parameters, "after_id", "query")["schema"]!, nullable: false);
        AssertUlidSchema(contract, FindParam(parameters, "X-Order", "header")["schema"]!, nullable: false);
        AssertUlidSchema(contract, FindParam(parameters, "from_id", "query")["schema"]!, nullable: false);
        AssertUlidSchema(contract, FindParam(parameters, "ToId", "query")["schema"]!, nullable: false);

        var typedOp = contract["paths"]!["/ulid-contract/typed/{ulidId}/{entityId}"]!["get"]!;
        var typedParams = typedOp["parameters"]!.AsArray();
        AssertUlidSchema(contract, FindParam(typedParams, "ulidId", "path")["schema"]!, nullable: false);
        AssertUlidSchema(contract, FindParam(typedParams, "cursor_ulid", "query")["schema"]!, nullable: false);
        AssertUuidSchema(contract, FindParam(typedParams, "entityId", "path")["schema"]!);
        AssertUuidSchema(contract, FindParam(typedParams, "cursor_entity", "query")["schema"]!);

        // Same-name parameters across path/query/header must match by both name and location
        var sameOp = contract["paths"]!["/ulid-contract/same-name/{id}"]!["post"]!;
        var sameParams = sameOp["parameters"]!.AsArray();
        AssertUlidSchema(contract, FindParam(sameParams, "id", "path")["schema"]!, nullable: false);
        var querySameView = ContractSchema.View(contract, FindParam(sameParams, "id", "query")["schema"]!)!;
        Assert.Null(querySameView.Text("pattern"));
        var headerSameView = ContractSchema.View(contract, FindParam(sameParams, "id", "header")["schema"]!)!;
        Assert.Contains("integer", headerSameView.Types);
        Assert.Null(headerSameView.Text("pattern"));

        var revOp = contract["paths"]!["/ulid-contract/rev-name/{id}"]!["get"]!;
        var revParams = revOp["parameters"]!.AsArray();
        Assert.Null(ContractSchema.View(contract, FindParam(revParams, "id", "path")["schema"]!)!.Text("pattern"));
        AssertUlidSchema(contract, FindParam(revParams, "id", "query")["schema"]!, nullable: false);

        // Array query parameters
        var arrOp = contract["paths"]!["/ulid-contract/array-query"]!["get"]!;
        var arrParams = arrOp["parameters"]!.AsArray();
        AssertUlidArraySchema(contract, FindParam(arrParams, "ids", "query")["schema"]!);
        AssertUlidArraySchema(contract, FindParam(arrParams, "typed_ids", "query")["schema"]!);

        // Body properties including arrays and dictionaries
        var props = contract["components"]!["schemas"]!["UlidContractInput"]!["properties"]!;
        AssertUlidSchema(contract, props["id"]!, nullable: false);
        AssertUlidSchema(contract, props["optional_id"]!, nullable: true);
        AssertUlidSchema(contract, props["patch_id"]!, nullable: false);
        AssertUlidSchema(contract, props["text_ulid"]!, nullable: false);
        AssertUlidSchema(contract, props["typed_ulid"]!, nullable: false);
        AssertUuidSchema(contract, props["typed_entity"]!);
        AssertUlidArraySchema(contract, props["ulid_array"]!);
        AssertUlidArraySchema(contract, props["typed_ulid_list"]!);
        AssertUlidMapSchema(contract, props["ulid_map"]!);
        AssertUlidMapSchema(contract, props["typed_ulid_map"]!);

        // Bounded check on the validated POST /ulid-contract/{id} and GET /ulid-contract/typed/... endpoints
        var issues = ContractBounds.Check(contract);
        Assert.DoesNotContain(issues, static i => i.Location.StartsWith("POST /ulid-contract/{id}", StringComparison.Ordinal));
        Assert.DoesNotContain(issues, static i => i.Location.StartsWith("GET /ulid-contract/typed/", StringComparison.Ordinal));

        var sample = new UlidContractController.UlidContractInput(
            Ulid.New(), null, PatchFields.Set(Ulid.New()), Ulid.New().ToString(),
            UlidId<UlidContractController.OrderTag>.New(), EntityId<UlidContractController.OrderTag>.New(),
            [Ulid.New()], [UlidId<UlidContractController.OrderTag>.New()],
            new Dictionary<string, Ulid>(), new Dictionary<string, UlidId<UlidContractController.OrderTag>>());
        var filterSample = new UlidContractController.UlidFilterQuery(Ulid.New(), null);
        Assert.Equal(26, sample.TextUlid.Length);
        Assert.NotNull(filterSample.FromId);
    }

    private static JsonNode FindParam(JsonArray parameters, string name, string location) =>
        parameters.Single(p =>
            string.Equals(p!["name"]?.GetValue<string>(), name, StringComparison.Ordinal)
            && string.Equals(p!["in"]?.GetValue<string>(), location, StringComparison.Ordinal))!;

    private static void AssertUlidSchema(JsonObject document, JsonNode node, bool nullable)
    {
        var view = ContractSchema.View(document, node)!;
        Assert.Contains("string", view.Types);
        if (nullable) Assert.Contains("null", view.Types);
        else Assert.DoesNotContain("null", view.Types);
        Assert.Equal(26m, view.Number("minLength"));
        Assert.Equal(26m, view.Number("maxLength"));
        Assert.Equal(ExpectedPattern, view.Text("pattern"));
    }

    private static void AssertUlidArraySchema(JsonObject document, JsonNode node)
    {
        var view = ContractSchema.View(document, node)!;
        Assert.Contains("array", view.Types);
        var items = view.Value["items"];
        Assert.NotNull(items);
        AssertUlidSchema(document, items!, nullable: false);
    }

    private static void AssertUlidMapSchema(JsonObject document, JsonNode node)
    {
        var view = ContractSchema.View(document, node)!;
        Assert.Contains("object", view.Types);
        var additional = view.Value["additionalProperties"];
        Assert.NotNull(additional);
        AssertUlidSchema(document, additional!, nullable: false);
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
            rules.Field(x => x.UlidArray, "max:10");
            rules.Field(x => x.TypedUlidList, "max:10");
        }
    }
}

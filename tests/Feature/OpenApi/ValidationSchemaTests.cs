using FluentValidation;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using Microsoft.OpenApi;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Feature.OpenApi;

public sealed class ValidationSchemaTests
{
    [Fact]
    public async Task NullableEnumPatchFieldUsesAnyOfWithoutMutatingSharedEnumSchema()
    {
        var contract = await GenerateContractAsync();
        var properties = contract["components"]!["schemas"]!["EnumPatchInput"]!["properties"]!;

        var current = ContractSchema.View(contract, properties["current"]);
        Assert.NotNull(current);
        Assert.NotNull(current.Value["enum"]);
        Assert.DoesNotContain("null", current.Types);

        var nextNode = properties["next"]!.AsObject();
        var next = ContractSchema.View(contract, nextNode);
        Assert.NotNull(next);
        Assert.NotNull(next.Value["enum"]);
        Assert.Contains("null", next.Types);
        Assert.NotNull(nextNode["anyOf"]);
        Assert.Null(nextNode["type"]);
        Assert.Equal(SchemaCasesController.StatusKind.Active, new SchemaCasesController.EnumPatchInput(new PatchField<SchemaCasesController.StatusKind>(SchemaCasesController.StatusKind.Active), default).Current.Value);
    }

    [Fact]
    public async Task NonContainerGenericsAreNotTreatedAsContainersAndNestedPatchContainersUnwrap()
    {
        var contract = await GenerateContractAsync();
        var properties = contract["components"]!["schemas"]!["ContainerPatchInput"]!["properties"]!;

        Assert.Null(properties["wrapped"]!["items"]);
        Assert.Null(properties["pair"]!["additionalProperties"]);

        var leafTypes = new[]
        {
            properties["patch_list"]!["items"],
            properties["nested_list"]!["items"]!["items"],
            properties["nested_map"]!["additionalProperties"]!["items"],
            properties["direct_sequence"]!["items"],
            properties["direct_map"]!["additionalProperties"],
        };
        Assert.All(leafTypes, node => Assert.Equal("string", node!["type"]?.GetValue<string>()));

        var sample = new SchemaCasesController.ContainerPatchInput(
            new SchemaCasesController.Box<PatchField<string>>(new PatchField<string>("a")),
            new SchemaCasesController.Pair<string, PatchField<string>>("k", new PatchField<string>("v")),
            default,
            null,
            null,
            null,
            null);
        Assert.Equal("a", sample.Wrapped?.Content.Value);
        Assert.Equal("v", sample.Pair?.Right.Value);
    }

    [Fact]
    public async Task EmailFormatUnaryPatchConvertAndHighPrecisionDecimalTieBreakerWork()
    {
        var contract = await GenerateContractAsync();
        var ruleShape = contract["components"]!["schemas"]!["RuleShapeInput"]!;
        var properties = ruleShape["properties"]!;

        Assert.Equal("email", properties["email"]!["format"]?.GetValue<string>());
        Assert.Equal(1.00000000000000002m, ContractSchema.View(contract, properties["amount"])!.Number("minimum"));
        Assert.Equal(2.00000000000000001m, ContractSchema.View(contract, properties["amount"])!.Number("maximum"));
        Assert.Equal(1, properties["converted"]!["minimum"]?.GetValue<int>());
        Assert.Equal(10, properties["converted"]!["maximum"]?.GetValue<int>());
        Assert.Null(ruleShape["required"]);

        var sample = new SchemaCasesController.RuleShapeInput("a@b.test", 1.5m, new PatchField<int>(5));
        Assert.Equal("a@b.test", sample.Email);
        Assert.Equal(1.5m, sample.Amount);
        Assert.Equal(5, sample.Converted.Value);
    }

    [Fact]
    public void UnwrapObjectReturnsNullForCyclicSchemas()
    {
        var anyOfA = new OpenApiSchema();
        var anyOfB = new OpenApiSchema { AnyOf = [anyOfA] };
        anyOfA.AnyOf = [anyOfB];
        Assert.Null(ValidationSchemaTransformer.UnwrapObject(anyOfA));

        var oneOfLoop = new OpenApiSchema();
        oneOfLoop.OneOf = [oneOfLoop];
        Assert.Null(ValidationSchemaTransformer.UnwrapObject(oneOfLoop));

        var document = new OpenApiDocument
        {
            Components = new OpenApiComponents
            {
                Schemas = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal),
            },
        };
        var reference = new OpenApiSchemaReference("Loop", document);
        document.Components.Schemas["Loop"] = new OpenApiSchema { AnyOf = [reference] };
        Assert.Null(ValidationSchemaTransformer.UnwrapObject(reference));
    }

    [Fact]
    public async Task DottedMemberRulesApplyToNestedSchemaProperties()
    {
        var contract = await GenerateContractAsync();
        var order = contract["components"]!["schemas"]!["DottedOrderInput"]!;
        var address = ContractSchema.View(contract, order["properties"]!["shipping_address"]);
        Assert.NotNull(address);
        var street = address.Properties!["street"]!;
        Assert.Equal(1, street["minLength"]?.GetValue<int>());
        Assert.Equal(80, street["maxLength"]?.GetValue<int>());
        Assert.Contains("street", address.Required);
        var billing = ContractSchema.View(contract, order["properties"]!["billing"]);
        Assert.NotNull(billing);
        Assert.Contains("null", billing.Types);
        Assert.Equal(50, billing.Properties!["street"]!["maxLength"]?.GetValue<int>());
        var fallbackNode = order["properties"]!["fallback_address"]!;
        var fallbackUnion = (fallbackNode["anyOf"] ?? fallbackNode["oneOf"])?.AsArray();
        Assert.NotNull(fallbackUnion);
        Assert.Contains(fallbackUnion, item => item?["$ref"] is not null);
        var fallback = ContractSchema.View(contract, fallbackNode);
        Assert.NotNull(fallback);
        Assert.Contains("null", fallback.Types);
        Assert.Equal(40, fallback.Properties!["street"]!["maxLength"]?.GetValue<int>());
        var priority = ContractSchema.View(contract, order["properties"]!["priority"]);
        Assert.NotNull(priority);
        Assert.Equal(1, priority.Number("minimum"));
        Assert.Equal(100, priority.Number("maximum"));
        var input = new SchemaCasesController.DottedOrderInput(
            new SchemaCasesController.ShippingAddress("Main"),
            new SchemaCasesController.FallbackAddress("Elm"),
            new SchemaCasesController.FallbackAddress("Pine"),
            new PatchField<SchemaCasesController.BillingAddress?>(new SchemaCasesController.BillingAddress("Oak")),
            new PatchField<int?>(5));
        Assert.Equal("Main", input.ShippingAddress.Street);
        Assert.Equal("Elm", input.FallbackAddress?.Street);
        Assert.Equal("Pine", input.SecondaryFallback?.Street);
        Assert.Equal("Oak", input.Billing.Value!.Street);
        Assert.Equal(5, input.Priority.Value);
    }

    [Fact]
    public async Task ExtendedValidationRulesMapToOpenApiBoundsFormatsEnumsAndUniqueItems()
    {
        var contract = await GenerateContractAsync();
        var extended = contract["components"]!["schemas"]!["ExtendedRulesInput"]!;
        var properties = extended["properties"]!;

        Assert.Equal(1, properties["tags"]!["minItems"]?.GetValue<int>());
        Assert.Equal(5, properties["tags"]!["maxItems"]?.GetValue<int>());
        Assert.True(properties["tags"]!["uniqueItems"]?.GetValue<bool>());

        Assert.Equal(2, properties["exact_tags"]!["minItems"]?.GetValue<int>());
        Assert.Equal(2, properties["exact_tags"]!["maxItems"]?.GetValue<int>());

        Assert.Equal(1, properties["range_tags"]!["minItems"]?.GetValue<int>());
        Assert.Equal(4, properties["range_tags"]!["maxItems"]?.GetValue<int>());

        Assert.Equal("uri", properties["website"]!["format"]?.GetValue<string>());
        Assert.Equal(200, properties["website"]!["maxLength"]?.GetValue<int>());
        Assert.Equal("uuid", properties["trace_id"]!["format"]?.GetValue<string>());
        Assert.Equal("ipv4", properties["source_ipv4"]!["format"]?.GetValue<string>());
        Assert.Equal("ipv6", properties["source_ipv6"]!["format"]?.GetValue<string>());

        var roleEnum = properties["role"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
        Assert.Equal(["admin"], roleEnum);
        var priorityEnum = properties["priority"]!["enum"]!.AsArray().Select(item => item!.GetValue<int>()).ToArray();
        Assert.Equal([1, 2], priorityEnum);

        Assert.Equal("^[A-Z]+$", properties["code"]!["pattern"]?.GetValue<string>());
        Assert.Equal("^A.*$", properties["code"]!["allOf"]![0]!["pattern"]?.GetValue<string>());

        Assert.Equal(1, properties["label"]!["minLength"]?.GetValue<int>());
        Assert.Equal(40, properties["label"]!["maxLength"]?.GetValue<int>());
        Assert.DoesNotContain("label", extended["required"]!.AsArray().Select(item => item!.GetValue<string>()));
        Assert.Equal(64, properties["x-api-key"]!["maxLength"]?.GetValue<int>());

        var issues = ContractBounds.Check(contract)
            .Where(issue => issue.Location.Contains("/v1/schema-cases/extended", StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(issues);

        var released = contract.DeepClone().AsObject();
        released["components"]!["schemas"]!["ExtendedRulesInput"]!["properties"]!["tags"]!.AsObject().Remove("uniqueItems");
        var diff = ContractComparison.Compare(released, contract);
        Assert.Contains(diff, issue => issue.Kind == ContractIssueKinds.Tightened && issue.Location.EndsWith(".tags", StringComparison.Ordinal));

        var sample = new SchemaCasesController.ExtendedRulesInput(
            ["a"], ["a", "b"], ["a"], "https://example.com", "0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10",
            "127.0.0.1", "::1", "admin", 1, "AB", PatchFields.Set("ok"), "key");
        Assert.Equal("key", sample.ApiKey);

        var scalarSchema = new OpenApiSchema { Type = JsonSchemaType.String };
        ValidationSchemaBounds.Apply(scalarSchema, new Larasharp.Framework.Validation.Validators.AllowedValuesValidator<object, object?>(
            [true, 2L, 3.5m, 4.5d, Guid.Empty, new object(), null], null));
        Assert.Equal(5, scalarSchema.Enum!.Count);

        var numericSchema = new OpenApiSchema { Type = JsonSchemaType.Number };
        ValidationSchemaBounds.Apply(numericSchema, new Larasharp.Framework.Validation.Validators.MultipleOfValidator<object, decimal>(2.5m));
        Assert.Equal(2.5m, numericSchema.MultipleOf);

        var passwordSchema = new OpenApiSchema { Type = JsonSchemaType.String };
        ValidationSchemaBounds.Apply(passwordSchema, new Larasharp.Framework.Validation.Validators.PasswordValidator<object>(new PasswordRule().Min(12)));
        Assert.Equal(12, passwordSchema.MinLength);
    }

    private static async Task<JsonObject> GenerateContractAsync()
    {
        var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                var orderValidator = new InlineValidator<SchemaCasesController.DottedOrderInput>();
                orderValidator.RuleFor(order => order.ShippingAddress.Street).NotEmpty().MaximumLength(80);
                orderValidator.RuleFor(order => order.FallbackAddress!.Street).MaximumLength(40).OverridePropertyName("fallback_address.street");
                orderValidator.RuleFor(order => order.Billing.Value!.Street)
                    .MaximumLength(50)
                    .When(order => order.Billing.IsSet && order.Billing.Value is not null)
                    .OverridePropertyName("billing.street");
                orderValidator.RuleFor(order => order.Priority.Value!.Value)
                    .InclusiveBetween(1, 100)
                    .When(order => order.Priority.IsSet && order.Priority.Value.HasValue);
                orderValidator.RuleFor(order => order.ShippingAddress.Street).MaximumLength(10).OverridePropertyName("missing.street");
                var ruleValidator = new InlineValidator<SchemaCasesController.RuleShapeInput>();
                ruleValidator.RuleFor(input => input.Email).EmailAddress();
                ruleValidator.RuleFor(input => input.Amount)
                    .GreaterThanOrEqualTo(1.00000000000000002m)
                    .GreaterThanOrEqualTo(1.00000000000000001m)
                    .LessThanOrEqualTo(2.00000000000000001m)
                    .LessThanOrEqualTo(2.00000000000000002m);
                ruleValidator.RuleFor(input => (decimal)input.Converted.Value)
                    .InclusiveBetween(1m, 10m)
                    .When(input => input.Converted.IsSet)
                    .OverridePropertyName("converted");
                var extendedValidator = new InlineValidator<SchemaCasesController.ExtendedRulesInput>();
                extendedValidator.RuleFor(input => input.Tags).NotEmpty().MaxItems(5).UniqueItems();
                extendedValidator.RuleForEach(input => input.Tags).MaximumLength(20);
                extendedValidator.RuleFor(input => input.ExactTags).ExactItems(2);
                extendedValidator.RuleForEach(input => input.ExactTags).MaximumLength(20);
                extendedValidator.RuleFor(input => input.RangeTags).ItemsBetween(1, 4);
                extendedValidator.RuleForEach(input => input.RangeTags).MaximumLength(20);
                extendedValidator.RuleFor(input => input.Website).Url().MaximumLength(200);
                extendedValidator.RuleFor(input => input.TraceId).Uuid();
                extendedValidator.RuleFor(input => input.SourceIpv4).Ipv4();
                extendedValidator.RuleFor(input => input.SourceIpv6).Ipv6();
                extendedValidator.RuleFor(input => input.Role).In("admin", "editor").In("admin", "viewer");
                extendedValidator.RuleFor(input => input.Priority).In(1, 2);
                extendedValidator.RuleFor(input => input.Code).Matches("^[A-Z]+$").Matches("^A.*$").MaximumLength(10);
                extendedValidator.RuleForPatch(input => input.Label, rule => rule.NotEmpty().MaximumLength(40));
                extendedValidator.RuleFor(input => input.ApiKey).NotEmpty().MaximumLength(64);
                TestRoutes.Controllers(typeof(SchemaCasesController))(services);
                services.AddTransient(_ => new SchemaCasesController());
                services.AddRequestValidator(new InlineValidator<SchemaCasesController.EnumPatchInput>());
                services.AddRequestValidator(new InlineValidator<SchemaCasesController.ContainerPatchInput>());
                services.AddRequestValidator(orderValidator);
                services.AddRequestValidator(ruleValidator);
                services.AddRequestValidator(extendedValidator);
            },
        });
        await using var lifetime = app.ConfigureAwait(false);
        return await Contract.GenerateAsync(app.Services, TestApi.Cancellation).ConfigureAwait(false);
    }
}

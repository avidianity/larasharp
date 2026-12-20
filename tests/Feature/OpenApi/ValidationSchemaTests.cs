using FluentValidation;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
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

        Assert.Equal("string", properties["patch_list"]!["items"]!["type"]?.GetValue<string>());
        Assert.Equal("string", properties["nested_list"]!["items"]!["items"]!["type"]?.GetValue<string>());
        Assert.Equal("string", properties["nested_map"]!["additionalProperties"]!["items"]!["type"]?.GetValue<string>());

        var sample = new SchemaCasesController.ContainerPatchInput(
            new SchemaCasesController.Box<PatchField<string>>(new PatchField<string>("a")),
            new SchemaCasesController.Pair<string, PatchField<string>>("k", new PatchField<string>("v")),
            default,
            null,
            null);
        Assert.Equal("a", sample.Wrapped?.Content.Value);
        Assert.Equal("v", sample.Pair?.Right.Value);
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
                TestRoutes.Controllers(typeof(SchemaCasesController))(services);
                services.AddTransient(_ => new SchemaCasesController());
                services.AddRequestValidator(new InlineValidator<SchemaCasesController.EnumPatchInput>());
                services.AddRequestValidator(new InlineValidator<SchemaCasesController.ContainerPatchInput>());
                services.AddRequestValidator(orderValidator);
            },
        });
        await using var lifetime = app.ConfigureAwait(false);
        return await Contract.GenerateAsync(app.Services, TestApi.Cancellation).ConfigureAwait(false);
    }
}

using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;
using Microsoft.OpenApi;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class ValidationAuditRegressionsTests
{
    public ValidationAuditRegressionsTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task ValidatedDoesNotLeakUndeclaredKeysUnderDeclaredParent()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["user"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["is_admin"] = true },
            ["items"] = new object?[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["secret"] = "leak" },
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "ok", ["secret"] = "leak" },
            },
        };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["user"] = "required|array",
            ["user.name"] = "string",
            ["items"] = "array",
            ["items.*.name"] = "string",
        };
        var validated = await DynamicValidator.Make(data, rules).ValidateAsync(ct);

        Assert.False(validated.ContainsKey("user"));
        var items = Assert.IsType<List<object?>>(validated["items"]);
        var row = Assert.IsType<Dictionary<string, object?>>(Assert.Single(items));
        Assert.Equal("ok", row["name"]);
        Assert.False(row.ContainsKey("secret"));
    }

    [Fact]
    public async Task ExcludingMultipleListRowsKeepsSurvivingRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = Dict(("rows", new object?[] { Dict(("n", "a")), Dict(("n", "b")), Dict(("n", "c")) }));
        var validated = await DynamicValidator.Make(data, RuleMap(("rows.*", "exclude_if:rows.*.n,a,b"))).ValidateAsync(ct);

        var survivor = SingleListEntry(validated, "rows");
        Assert.Equal("c", survivor["n"]);
    }

    [Fact]
    public async Task DottedRootKeyDoesNotBypassNestedCrossFieldRule()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = Dict(("account", Dict(("type", "business"))), ("account.type", "personal"), ("tax_id", ""));
        var result = await DynamicValidator.Make(data, RuleMap(("tax_id", "required_if:account.type,business"))).CheckAsync(ct);

        Assert.True(result.Fails);
        Assert.True(result.Errors.ContainsKey("tax_id"));
    }

    [Fact]
    public async Task DottedKeysUnderWildcardsDoNotCrashOrNest()
    {
        var ct = TestContext.Current.CancellationToken;
        var nested = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["prefs"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["a.b"] = new object?[] { 1 } },
        };
        var nestedValidated = await DynamicValidator.Make(
            nested,
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["prefs.*.*"] = "integer" }).ValidateAsync(ct);
        var nestedPrefs = Assert.IsType<Dictionary<string, object?>>(nestedValidated["prefs"]);
        Assert.Equal([1], Assert.IsType<List<object?>>(nestedPrefs["a.b"]));

        var flat = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["prefs"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["a.b"] = "v" },
        };
        var flatValidated = await DynamicValidator.Make(
            flat,
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["prefs.*"] = "string" }).ValidateAsync(ct);
        var flatPrefs = Assert.IsType<Dictionary<string, object?>>(flatValidated["prefs"]);
        Assert.Equal("v", flatPrefs["a.b"]);
        Assert.False(flatPrefs.ContainsKey("a"));
    }

    [Fact]
    public async Task DecimalBoundaryTwoTo96FailsValidationWithoutOverflowException()
    {
        var ct = TestContext.Current.CancellationToken;
        const double twoTo96 = 79228162514264337593543950336d;
        using var doc = JsonDocument.Parse("""{"n":79228162514264337593543950336,"other":10}""");
        var dynData = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["n"] = doc.RootElement.GetProperty("n"),
            ["neg"] = -twoTo96,
            ["other"] = 10,
        };
        var dynRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["n"] = "numeric|max:10",
            ["neg"] = "numeric|gt:other",
        };
        var dynResult = await DynamicValidator.Make(dynData, dynRules).CheckAsync(ct);
        Assert.True(dynResult.Fails);
        Assert.Equal(["n", "neg"], dynResult.Errors.Keys.OrderBy(static k => k, StringComparer.Ordinal).ToArray());

        IValidator<BoundaryModel> typed = new BoundaryValidator();
        var typedResult = await typed.ValidateAsync(new BoundaryModel(twoTo96, 10d), ct);
        Assert.False(typedResult.IsValid);
        Assert.Equal(["amount", "other"], typedResult.Errors.Select(static e => e.PropertyName).OrderBy(static k => k, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task StructuralEqualityForSameAndDistinctInBothEngines()
    {
        var ct = TestContext.Current.CancellationToken;
        var dynSame = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["a"] = new object?[] { 1 }, ["b"] = new object?[] { 2 } },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["a"] = "same:b" }).CheckAsync(ct);
        Assert.True(dynSame.Fails);

        IValidator<ListPairModel> typedSame = new ListPairValidator();
        Assert.False((await typedSame.ValidateAsync(new ListPairModel([1], [2]), ct)).IsValid);
        Assert.True((await typedSame.ValidateAsync(new ListPairModel([1], [1]), ct)).IsValid);

        var distinctDicts = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["items"] = new object?[]
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["a"] = 1 },
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["a"] = 2 },
                },
            },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["items.*"] = "distinct" }).CheckAsync(ct);
        Assert.True(distinctDicts.IsValid);

        var dupDicts = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["items"] = new object?[]
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["a"] = 1 },
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["a"] = 1 },
                },
            },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["items.*"] = "distinct" }).CheckAsync(ct);
        Assert.True(dupDicts.Fails);
    }

    [Fact]
    public async Task ExcludingParentSkipsAndExcludesChildRulesRegardlessOfOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["skip"] = true,
            ["address"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["street"] = "" },
        };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["address.street"] = "required",
            ["address"] = "exclude_if:skip,true",
        };
        var result = await DynamicValidator.Make(data, rules).CheckAsync(ct);

        Assert.True(result.IsValid);
        Assert.False(result.Validated().ContainsKey("address"));
    }

    [Fact]
    public async Task RuleWhenModifiersHonorCondition()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<WhenModifierModel> validator = new WhenModifierValidator();

        var nullResult = await validator.ValidateAsync(new WhenModifierModel(null, "ab", "12345"), ct);
        Assert.False(nullResult.IsValid);
        Assert.Contains(nullResult.Errors, static e => e.PropertyName == "req");
        Assert.Equal(2, nullResult.Errors.Count(static e => e.PropertyName == "bail_field"));
        Assert.DoesNotContain(nullResult.Errors, static e => e.PropertyName == "num_field");

        var dynamicFlag = false;
        IValidator<SingleStringModel> dynWhen = new DynamicWhenSometimesValidator(() => dynamicFlag);
        Assert.False((await dynWhen.ValidateAsync(new SingleStringModel(null), ct)).IsValid);
        dynamicFlag = true;
        Assert.True((await dynWhen.ValidateAsync(new SingleStringModel(null), ct)).IsValid);
    }

    [Fact]
    public async Task ForEachResolvesSiblingAndRootFieldsAndSupportsDynamicExclude()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<ForEachOrder> typed = new ForEachOrderValidator();
        Assert.False((await typed.ValidateAsync(new ForEachOrder("loose", [new ForEachItem("blocked")], ["ok"]), ct)).IsValid);
        Assert.True((await typed.ValidateAsync(new ForEachOrder("loose", [new ForEachItem("ok")], [""]), ct)).IsValid);
        Assert.False((await typed.ValidateAsync(new ForEachOrder("strict", [new ForEachItem("ok")], [""]), ct)).IsValid);

        var dynData = Dict(("items", new object?[] { Dict(("type", "skip")), Dict(("type", "keep")) }));
        var validated = await DynamicValidator.Make(dynData, RuleMap(("items", [Rule.ForEach("exclude_if:type,skip|array")]))).ValidateAsync(ct);
        var kept = SingleListEntry(validated, "items");
        Assert.Equal("keep", kept["type"]);
    }

    [Fact]
    public async Task EnumRuleSupportsSnakeCaseWireNamesAndPreservesOpenApiEnum()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<OrderStatusInput> validator = new OrderStatusValidator();
        Assert.True((await validator.ValidateAsync(new OrderStatusInput("in_progress", OrderStatus.InProgress, 1), ct)).IsValid);
        Assert.True((await validator.ValidateAsync(new OrderStatusInput("InProgress", OrderStatus.Pending, 0), ct)).IsValid);
        Assert.False((await validator.ValidateAsync(new OrderStatusInput("completed", OrderStatus.Pending, 0), ct)).IsValid);
        Assert.False((await validator.ValidateAsync(new OrderStatusInput("in_progress", OrderStatus.Pending, 2), ct)).IsValid);

        var enumSchema = new OpenApiSchema
        {
            Type = JsonSchemaType.String,
            Enum = [JsonValue.Create("pending"), JsonValue.Create("in_progress"), JsonValue.Create("completed")],
        };
        var descriptor = validator.CreateDescriptor();
        foreach (var item in descriptor.GetValidatorsForMember("status_enum"))
        {
            ValidationSchemaBounds.Apply(enumSchema, item.Validator);
        }

        Assert.Equal(["pending", "in_progress"], enumSchema.Enum!.Select(static n => n.GetValue<string>()).ToArray());

        var intSchema = new OpenApiSchema { Type = JsonSchemaType.Integer };
        foreach (var item in descriptor.GetValidatorsForMember("status_code"))
        {
            ValidationSchemaBounds.Apply(intSchema, item.Validator);
        }

        Assert.Equal([0, 1], intSchema.Enum!.Select(static n => n.GetValue<int>()).ToArray());
    }

    [Fact]
    public async Task DateRulesAcceptClrDateTypesInBothEngines()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<ClrDateModel> typed = new ClrDateValidator();
        var ok = await typed.ValidateAsync(
            new ClrDateModel(new DateOnly(2026, 5, 1), new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), DateTimeOffset.UtcNow), ct);
        Assert.True(ok.IsValid);

        var dynData = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["d1"] = new DateOnly(2026, 5, 1),
            ["d2"] = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
            ["d3"] = DateTimeOffset.UtcNow,
        };
        var dynRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["d1"] = "date",
            ["d2"] = [Rule.Date()],
            ["d3"] = [Rule.Date().After("2020-01-01")],
        };
        Assert.True((await DynamicValidator.Make(dynData, dynRules).CheckAsync(ct)).IsValid);
    }

    [Theory]
    [InlineData("required_if:typo,1")]
    [InlineData("required_unless:typo,1")]
    [InlineData("required_with:typo")]
    [InlineData("required_with_all:typo")]
    [InlineData("required_without:typo")]
    [InlineData("required_without_all:typo")]
    [InlineData("required_if_accepted:typo")]
    [InlineData("required_if_declined:typo")]
    [InlineData("present_if:typo,1")]
    [InlineData("present_unless:typo,1")]
    [InlineData("present_with:typo")]
    [InlineData("present_with_all:typo")]
    [InlineData("missing_if:typo,1")]
    [InlineData("missing_unless:typo,1")]
    [InlineData("missing_with:typo")]
    [InlineData("missing_with_all:typo")]
    [InlineData("prohibited_if:typo,1")]
    [InlineData("prohibited_unless:typo,1")]
    [InlineData("prohibited_if_accepted:typo")]
    [InlineData("prohibited_if_declined:typo")]
    [InlineData("prohibits:typo")]
    [InlineData("exclude_if:typo,1")]
    [InlineData("exclude_unless:typo,1")]
    [InlineData("exclude_with:typo")]
    [InlineData("exclude_without:typo")]
    [InlineData("accepted_if:typo,1")]
    [InlineData("declined_if:typo,1")]
    [InlineData("same:typo")]
    [InlineData("different:typo")]
    [InlineData("in_array:typo.*")]
    [InlineData("gt:typo")]
    [InlineData("gte:typo")]
    [InlineData("lt:typo")]
    [InlineData("lte:typo")]
    [InlineData("after:typo")]
    [InlineData("after_or_equal:typo")]
    [InlineData("before:typo")]
    [InlineData("before_or_equal:typo")]
    [InlineData("date_equals:typo")]
    public void MisspelledCrossFieldTargetThrowsAtCompileTime(string ruleString)
    {
        IValidator<CrossFieldModel> validator = new SpecStringValidator(ruleString);
        Assert.Throws<ArgumentException>(() => validator.Validate(new CrossFieldModel("x")));
    }

    private static Dictionary<string, object?> SingleListEntry(IReadOnlyDictionary<string, object?> validated, string key) =>
        Assert.IsType<Dictionary<string, object?>>(Assert.Single(Assert.IsType<List<object?>>(validated[key])));

    private static Dictionary<string, object?> Dict(params (string Key, object? Value)[] entries) =>
        entries.ToDictionary(static e => e.Key, static e => e.Value, StringComparer.Ordinal);

    private static Dictionary<string, RuleSpec> RuleMap(params (string Key, RuleSpec Value)[] entries) =>
        entries.ToDictionary(static e => e.Key, static e => e.Value, StringComparer.Ordinal);

    private enum OrderStatus
    {
        Pending = 0,
        InProgress = 1,
        Completed = 2,
    }

    private sealed record BoundaryModel(double Amount, double Other);

    private sealed class BoundaryValidator : Validator<BoundaryModel>
    {
        protected override void Rules(RuleBuilder<BoundaryModel> rules)
        {
            rules.Field(x => x.Amount, "numeric|max:10");
            rules.Field(x => x.Other, "gt:amount");
        }
    }

    private sealed record ListPairModel(List<int> A, List<int> B);

    private sealed class ListPairValidator : Validator<ListPairModel>
    {
        protected override void Rules(RuleBuilder<ListPairModel> rules) =>
            rules.Field(x => x.A, "same:b");
    }

    private sealed record WhenModifierModel(string? Req, string BailField, string NumField);

    private sealed class WhenModifierValidator : Validator<WhenModifierModel>
    {
        protected override void Rules(RuleBuilder<WhenModifierModel> rules)
        {
            rules.Field(x => x.Req, [Rule.When(false, "sometimes"), Rule.Required()]);
            rules.Field(x => x.BailField, [Rule.When(false, "bail"), "min:5", "email"]);
            rules.Field(x => x.NumField, [Rule.When(false, "numeric"), "max:5"]);
        }
    }

    private sealed record SingleStringModel(string? Value);

    private sealed class DynamicWhenSometimesValidator(Func<bool> flag) : Validator<SingleStringModel>
    {
        protected override void Rules(RuleBuilder<SingleStringModel> rules) =>
            rules.Field(x => x.Value, [Rule.When(flag, "sometimes"), Rule.Required()]);
    }

    private sealed record CrossFieldModel(string? Value);

    private sealed class SpecStringValidator(RuleSpec spec) : Validator<CrossFieldModel>
    {
        protected override void Rules(RuleBuilder<CrossFieldModel> rules) =>
            rules.Field(x => x.Value, spec);
    }

    private sealed record ForEachItem(string Type);

    private sealed record ForEachOrder(string Mode, List<ForEachItem> Items, List<string?> Tags);

    private sealed class ForEachOrderValidator : Validator<ForEachOrder>
    {
        protected override void Rules(RuleBuilder<ForEachOrder> rules)
        {
            rules.Field(x => x.Items, [Rule.ForEach("prohibited_if:type,blocked")]);
            rules.Field(x => x.Tags, [Rule.ForEach("required_if:mode,strict")]);
        }
    }

    private sealed record OrderStatusInput(string StatusText, OrderStatus StatusEnum, int StatusCode);

    private sealed class OrderStatusValidator : Validator<OrderStatusInput>
    {
        protected override void Rules(RuleBuilder<OrderStatusInput> rules)
        {
            rules.Field(x => x.StatusText, [Rule.Enum<OrderStatus>().Except(OrderStatus.Completed)]);
            rules.Field(x => x.StatusEnum, [Rule.Enum<OrderStatus>().Only(OrderStatus.Pending, OrderStatus.InProgress)]);
            rules.Field(x => x.StatusCode, [Rule.Enum<OrderStatus>().Only(OrderStatus.Pending, OrderStatus.InProgress)]);
        }
    }

    private sealed record ClrDateModel(DateOnly? StartDate, DateTime CreatedAt, DateTimeOffset? UpdatedAt);

    private sealed class ClrDateValidator : Validator<ClrDateModel>
    {
        protected override void Rules(RuleBuilder<ClrDateModel> rules)
        {
            rules.Field(x => x.StartDate, "date");
            rules.Field(x => x.CreatedAt, [Rule.Date()]);
            rules.Field(x => x.UpdatedAt, [Rule.Date().After("2020-01-01")]);
        }
    }
}

using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class Phase1FinalRegressionsTests
{
    public Phase1FinalRegressionsTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task NestedForEachAndAnyOfWithCrossFieldRulesLandOnExactKeys()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["strict"] = true,
            ["m"] = new object?[] { new object?[] { "ok", "" } },
        };
        var nestedRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["m"] = [Rule.ForEach([Rule.ForEach("required_if:strict,true")])],
        };
        var nestedResult = await DynamicValidator.Make(data, nestedRules).CheckAsync(ct);
        Assert.True(nestedResult.Fails);
        Assert.True(nestedResult.Errors.ContainsKey("m.0.1"));
        Assert.False(nestedResult.Errors.ContainsKey("m.0"));
        Assert.DoesNotContain(nestedResult.Errors["m.0.1"], static e => e.Contains("value.1", StringComparison.Ordinal));

        var anyOfData = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["strict"] = true,
            ["m"] = new object?[] { "ok", "" },
        };
        var anyOfRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["m"] = [Rule.AnyOf([Rule.ForEach("required_if:strict,true")], "string")],
        };
        var anyOfFail = await DynamicValidator.Make(anyOfData, anyOfRules).CheckAsync(ct);
        Assert.True(anyOfFail.Fails);
        Assert.True(anyOfFail.Errors.ContainsKey("m.1"));

        anyOfData["m"] = "plain-text";
        Assert.False((await DynamicValidator.Make(anyOfData, anyOfRules).CheckAsync(ct)).Fails);

        IValidator<MatrixPayload> typed = new MatrixValidator();
        var typedFail = await typed.ValidateAsync(new MatrixPayload("strict", [["ok", ""]]), ct);
        Assert.False(typedFail.IsValid);
        Assert.Contains(typedFail.Errors, static e => e.PropertyName == "m.0.1" && !e.ErrorMessage.Contains("value.1", StringComparison.Ordinal));
        Assert.True((await typed.ValidateAsync(new MatrixPayload("relaxed", [["ok", ""]]), ct)).IsValid);
    }

    [Fact]
    public async Task TypedPatchUnwrapsSiblingPatchFieldProperties()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<PatchOrderPayload> validator = new PatchOrderValidator();

        var unsetResult = await validator.ValidateAsync(MakePatchOrder(default), ct);
        Assert.DoesNotContain(unsetResult.Errors, static e => e.PropertyName == "reason");
        Assert.DoesNotContain(unsetResult.Errors, static e => e.PropertyName == "note");
        Assert.Contains(unsetResult.Errors, static e => e.PropertyName == "confirm");

        var paidResult = await validator.ValidateAsync(MakePatchOrder(PatchFields.Set<string?>("paid")), ct);
        Assert.Contains(paidResult.Errors, static e => e.PropertyName == "reason");
        Assert.Contains(paidResult.Errors, static e => e.PropertyName == "note");
        Assert.DoesNotContain(paidResult.Errors, static e => e.PropertyName == "confirm");
    }

    private static PatchOrderPayload MakePatchOrder(PatchField<string?> status) =>
        new(status, PatchFields.Set<string?>(null), PatchFields.Set<string?>("memo"), PatchFields.Set<string?>("paid"));

    [Fact]
    public async Task ClrPropertiesOnContainersDoNotShadowRootDataKeysInsideForEach()
    {
        var ct = TestContext.Current.CancellationToken;
        var prohibitedData = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["count"] = 5,
            ["items"] = new object?[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["label"] = "a" },
            },
        };
        var prohibitedRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["items"] = [Rule.ForEach("prohibited_if:count,5")],
        };
        var prohibited = await DynamicValidator.Make(prohibitedData, prohibitedRules).CheckAsync(ct);
        Assert.True(prohibited.Fails);
        Assert.True(prohibited.Errors.ContainsKey("items.0"));

        var excludeData = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["count"] = 5,
            ["items"] = new object?[] { "x" },
        };
        var excludeRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["items"] = [Rule.ForEach("exclude_with:count|min:10")],
        };
        var excluded = await DynamicValidator.Make(excludeData, excludeRules).CheckAsync(ct);
        Assert.False(excluded.Fails);
        Assert.Empty((List<object?>)excluded.Validated()["items"]!);
    }

    [Fact]
    public async Task PreservesExplicitNullParentInValidatedWhileDroppingEmptyWildcardContainer()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["user"] = null,
            ["tags"] = Array.Empty<string>(),
        };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["user"] = "nullable|array",
            ["user.name"] = "required_with:user|string",
            ["tags"] = "array",
            ["tags.*"] = "string",
        };
        var result = await DynamicValidator.Make(data, rules).CheckAsync(ct);
        Assert.False(result.Fails);
        var validated = result.Validated();
        Assert.True(validated.ContainsKey("user"));
        Assert.Null(validated["user"]);
        Assert.False(validated.ContainsKey("tags"));
    }

    [Fact]
    public async Task TypedEachSkipsEmptyStringsForOptionalRules()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<TagsPayload> validator = new OptionalTagsValidator();

        Assert.True((await validator.ValidateAsync(new TagsPayload(["alpha", ""]), ct)).IsValid);

        var tooShort = await validator.ValidateAsync(new TagsPayload(["alpha", "ab"]), ct);
        Assert.False(tooShort.IsValid);
        Assert.Contains(tooShort.Errors, static e => e.PropertyName == "tags[1]");

        IValidator<RequiredTagsPayload> requiredValidator = new RequiredTagsValidator();
        var emptyRequired = await requiredValidator.ValidateAsync(new RequiredTagsPayload(["alpha", ""]), ct);
        Assert.False(emptyRequired.IsValid);
    }

    [Fact]
    public async Task DynamicWhenBailStopsSubsequentRulesWhenConditionIsTrue()
    {
        var ct = TestContext.Current.CancellationToken;
        var shouldBail = true;
        IValidator<CodePayload> validator = new DynamicBailValidator(() => shouldBail);

        var bailed = await validator.ValidateAsync(new CodePayload("x"), ct);
        Assert.False(bailed.IsValid);
        Assert.Single(bailed.Errors);

        shouldBail = false;
        var allErrors = await validator.ValidateAsync(new CodePayload("x"), ct);
        Assert.False(allErrors.IsValid);
        Assert.Equal(2, allErrors.Errors.Count);
    }

    private sealed record MatrixPayload(string Mode, List<List<string>> M);

    private sealed class MatrixValidator : Validator<MatrixPayload>
    {
        protected override void Rules(RuleBuilder<MatrixPayload> rules) =>
            rules.Field(x => x.M, [Rule.ForEach([Rule.ForEach("required_if:mode,strict")])]);
    }

    private sealed record PatchOrderPayload(
        PatchField<string?> Status,
        PatchField<string?> Reason,
        PatchField<string?> Note,
        PatchField<string?> Confirm);

    private sealed class PatchOrderValidator : Validator<PatchOrderPayload>
    {
        protected override void Rules(RuleBuilder<PatchOrderPayload> rules) =>
            rules.Patch(x => x.Reason, "required_if:status,paid")
                .Patch(x => x.Note, "prohibited_if:status,paid")
                .Patch(x => x.Confirm, "same:status");
    }

    private sealed record TagsPayload(List<string> Tags);

    private sealed class OptionalTagsValidator : Validator<TagsPayload>
    {
        protected override void Rules(RuleBuilder<TagsPayload> rules) =>
            rules.Each(x => x.Tags, "min:3");
    }

    private sealed record RequiredTagsPayload(List<string> Tags);

    private sealed class RequiredTagsValidator : Validator<RequiredTagsPayload>
    {
        protected override void Rules(RuleBuilder<RequiredTagsPayload> rules) =>
            rules.Each(x => x.Tags, "required|min:3");
    }

    private sealed record CodePayload(string Code);

    private sealed class DynamicBailValidator(Func<bool> bailCondition) : Validator<CodePayload>
    {
        protected override void Rules(RuleBuilder<CodePayload> rules) =>
            rules.Field(x => x.Code, [Rule.When(bailCondition, "bail"), Rule.Min(5), Rule.Email()]);
    }
}

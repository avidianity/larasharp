using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class RuleValidationErrorsTests
{
    public RuleValidationErrorsTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task RejectsUnknownRulesWrongTypesMalformedArgsAndMissingServices()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Throws<InvalidOperationException>(() => ((IValidator<IntBox>)new IntRuleValidator("bogus_rule")).Validate(new IntBox(1)));
        Assert.Throws<InvalidOperationException>(() => ((IValidator<IntBox>)new IntRuleValidator("email")).Validate(new IntBox(1)));
        Assert.Throws<ArgumentException>(() => ((IValidator<IntBox>)new IntRuleValidator("min:1.5")).Validate(new IntBox(1)));
        Assert.Throws<ArgumentException>(() => ((IValidator<IntBox>)new IntRuleValidator("min:abc")).Validate(new IntBox(1)));
        Assert.Throws<ArgumentException>(() => ((IValidator<IntBox>)new IntRuleValidator("between:10,5")).Validate(new IntBox(1)));
        Assert.Throws<ArgumentException>(() => ((IValidator<IntBox>)new IntRuleValidator("gt:nonexistent")).Validate(new IntBox(1)));
        Assert.Throws<ArgumentException>(() => ((IValidator<IntBox>)new IntRuleValidator("required_if:only_field")).Validate(new IntBox(1)));
        Assert.Throws<ArgumentException>(() => ((IValidator<StringBox>)new StringRuleValidator("exists:users;drop")).Validate(new StringBox("a")));
        Assert.Throws<ArgumentException>(() => ((IValidator<StringBox>)new StringRuleValidator("encoding:not-a-real-encoding")).Validate(new StringBox("a")));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IValidator<StringBox>)new StringRuleValidator("exists:users,email")).ValidateAsync(new StringBox("a"), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IValidator<StringBox>)new StringRuleValidator("unique:users,email")).ValidateAsync(new StringBox("a"), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IValidator<StringBox>)new StringRuleValidator("current_password")).ValidateAsync(new StringBox("a"), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IValidator<StringBox>)new StringRuleValidator("email:dns")).ValidateAsync(new StringBox("a@b.c"), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IValidator<StringBox>)new StringRuleValidator([Rule.Password().Uncompromised()])).ValidateAsync(new StringBox("Abcdef1!"), ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DynamicValidator.Make(new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = 1 }, new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["x"] = "unknown_rule" }).CheckAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DynamicValidator.Make(new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = "a" }, new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["x"] = [Rule.Unique("users")] }).CheckAsync(ct));
    }

    [Fact]
    public async Task NullableDoesNotDisableImplicitRulesAndSometimesChecksPropertyValue()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<NullableImplicitModel> typed = new NullableImplicitValidator();

        var nullFail = await typed.ValidateAsync(new NullableImplicitModel(null, null, null, "1", null), ct);
        Assert.False(nullFail.IsValid);
        Assert.Contains(nullFail.Errors, static e => e.PropertyName == "req");
        Assert.Contains(nullFail.Errors, static e => e.PropertyName == "req_if");
        Assert.Contains(nullFail.Errors, static e => e.PropertyName == "acc_if");
        Assert.DoesNotContain(nullFail.Errors, static e => e.PropertyName == "sometimes_val");

        var sometimesFail = await typed.ValidateAsync(new NullableImplicitModel("ok", "ok", "yes", "1", "ab"), ct);
        Assert.False(sometimesFail.IsValid);
        Assert.Single(sometimesFail.Errors);
        Assert.Equal("sometimes_val", sometimesFail.Errors[0].PropertyName);

        var dynRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["req"] = "nullable|required",
            ["req_if"] = "nullable|required_if:t,1",
            ["acc_if"] = "nullable|accepted_if:t,1",
        };
        var dynData = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["req"] = null,
            ["req_if"] = null,
            ["acc_if"] = null,
            ["t"] = "1",
        };
        var dynResult = await DynamicValidator.Make(dynData, dynRules).CheckAsync(ct);
        Assert.True(dynResult.Fails);
        Assert.True(dynResult.Errors.ContainsKey("req"));
        Assert.True(dynResult.Errors.ContainsKey("req_if"));
        Assert.True(dynResult.Errors.ContainsKey("acc_if"));
    }

    [Fact]
    public async Task RequiredTreatsFalseAndZeroAsFilledAndOptionalFormatSkipsEmptyString()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<LaravelConsistencyModel> typed = new LaravelConsistencyValidator();

        var ok = await typed.ValidateAsync(new LaravelConsistencyModel(false, 0, "", "2026-05-01"), ct);
        Assert.True(ok.IsValid);

        var bad = await typed.ValidateAsync(new LaravelConsistencyModel(false, 0, "not-an-email", "05/01/2026"), ct);
        Assert.False(bad.IsValid);
        Assert.Contains(bad.Errors, static e => e.PropertyName == "optional_email");
        Assert.Contains(bad.Errors, static e => e.PropertyName == "date_text");
    }

    [Fact]
    public async Task RuleWhenEvaluatesPerRunAndSupportsTypedWhenAndMessagesAndAttributes()
    {
        var ct = TestContext.Current.CancellationToken;
        var strict = false;
        IValidator<ConditionalModel> validator = new ConditionalValidator(() => strict);

        Assert.True((await validator.ValidateAsync(new ConditionalModel(false, "a", "x", [new ChildItem("")]), ct)).IsValid);

        strict = true;
        var failed = await validator.ValidateAsync(new ConditionalModel(true, "a", "bad", [new ChildItem("")]), ct);
        Assert.False(failed.IsValid);
        Assert.Contains(failed.Errors, static e => e.PropertyName == "code" && e.ErrorMessage == "Code must be at least 5 chars.");
        Assert.Contains(failed.Errors, static e => e.PropertyName == "contact" && e.ErrorMessage.Contains("primary contact", StringComparison.Ordinal));
        Assert.Contains(failed.Errors, static e => e.PropertyName == "items[0].sku" && e.ErrorMessage == "Item SKU missing.");
    }

    [Fact]
    public async Task DistinctStrictAndIgnoreCaseWorkOnWildcardAndTypedCollections()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tags"] = new object?[] { "Alpha", "alpha" },
            ["mixed"] = new object?[] { 1, "1" },
        };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["tags.*"] = [Rule.Distinct().IgnoreCase()],
            ["mixed.*"] = [Rule.Distinct().Strict()],
        };
        var result = await DynamicValidator.Make(data, rules).CheckAsync(ct);
        Assert.True(result.Fails);
        Assert.True(result.Errors.ContainsKey("tags.0"));
        Assert.True(result.Errors.ContainsKey("tags.1"));
        Assert.False(result.Errors.ContainsKey("mixed.0"));
        Assert.False(result.Errors.ContainsKey("mixed.1"));

        var image = Rule.Image().Max(5).AllowSvgFiles();
        Assert.True(image.AllowSvg);
        Assert.Equal(5 * 1024, image.MaxBytes);
    }

    private sealed record IntBox(int Value);

    private sealed class IntRuleValidator(RuleSpec spec) : Validator<IntBox>
    {
        protected override void Rules(RuleBuilder<IntBox> rules) => rules.Field(x => x.Value, spec);
    }

    private sealed record StringBox(string? Value);

    private sealed class StringRuleValidator(RuleSpec spec) : Validator<StringBox>
    {
        protected override void Rules(RuleBuilder<StringBox> rules) => rules.Field(x => x.Value, spec);
    }

    private sealed record NullableImplicitModel(string? Req, string? ReqIf, string? AccIf, string T, string? SometimesVal);

    private sealed class NullableImplicitValidator : Validator<NullableImplicitModel>
    {
        protected override void Rules(RuleBuilder<NullableImplicitModel> rules) =>
            rules.Field(x => x.Req, "nullable|required")
                .Field(x => x.ReqIf, "nullable|required_if:t,1")
                .Field(x => x.AccIf, "nullable|accepted_if:t,1")
                .Field(x => x.SometimesVal, "sometimes|min:5");
    }

    private sealed record LaravelConsistencyModel(bool Active, int Count, string OptionalEmail, string DateText);

    private sealed class LaravelConsistencyValidator : Validator<LaravelConsistencyModel>
    {
        protected override void Rules(RuleBuilder<LaravelConsistencyModel> rules) =>
            rules.Field(x => x.Active, [Rule.Required()])
                .Field(x => x.Count, [Rule.Required()])
                .Field(x => x.OptionalEmail, [Rule.Email()])
                .Field(x => x.DateText, [Rule.DateFormat("Y-m-d")]);
    }

    private sealed record ChildItem(string Sku);

    private sealed record ConditionalModel(bool RequireItems, string Code, string Contact, List<ChildItem> Items);

    private sealed class ConditionalValidator(Func<bool> isStrict) : Validator<ConditionalModel>
    {
        protected override void Rules(RuleBuilder<ConditionalModel> rules)
        {
            rules.Field(x => x.Code, [Rule.When(isStrict, "min:5")]);
            rules.Field(x => x.Contact, [Rule.When(isStrict, Rule.AnyOf("email", "uuid"))]);
            rules.When(x => x.RequireItems, r => r.Each(x => x.Items, item => item.Field(i => i.Sku, "required")));
        }

        protected override IReadOnlyDictionary<string, string> Messages() => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["code.min"] = "Code must be at least :min chars.",
            ["items.*.sku.required"] = "Item SKU missing.",
        };

        protected override IReadOnlyDictionary<string, string> Attributes() => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["contact"] = "primary contact",
        };
    }
}

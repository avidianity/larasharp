using FluentValidation;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Rules;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class BoundFormatAndPatternCompilerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void BoundCompilerCoversAllNumericAndCollectionTypesAndBetween()
    {
        var file = new FormFile(new MemoryStream(new byte[2048]), 0, 2048, "f", "f.bin");
        var valid = new AllNumericBounds(
            ShortVal: 5, NullShort: 5,
            IntVal: 5, NullInt: 5,
            LongVal: 5, NullLong: 5,
            DecVal: 5m, NullDec: 5m,
            DblVal: 5.0, NullDbl: 5.0,
            FltVal: 5f, NullFlt: 5f,
            BoxedVal: 5,
            Text: "abc",
            File: file,
            Items: ["a", "b"],
            NumText: "12.5",
            IntText: "42",
            BoxedNum: 3.14,
            BoxedInt: 7,
            DictVal: new Dictionary<string, object?> { ["a"] = 1 });

        IValidator<AllNumericBounds> validator = new AllNumericBoundsValidator();
        Assert.True(validator.Validate(valid).IsValid);

        var invalid = valid with
        {
            ShortVal = 99,
            LongVal = 99,
            DecVal = 99m,
            DblVal = 99.0,
            FltVal = 99f,
            BoxedVal = 99,
            Text = "x",
            File = new FormFile(new MemoryStream(new byte[100]), 0, 100, "f", "f.bin"),
            Items = ["only-one"],
            NumText = "nope",
            IntText = "1.5",
            BoxedNum = "nope",
            BoxedInt = 1.5,
            DictVal = new Dictionary<string, object?> { ["bad"] = 1 },
        };
        var failed = validator.Validate(invalid);
        Assert.False(failed.IsValid);

        var nonArrayDict = validator.Validate(valid with { DictVal = "not-array" });
        Assert.False(nonArrayDict.IsValid);

        var nullOptionals = validator.Validate(valid with
        {
            NullShort = null, NullInt = null, NullLong = null,
            NullDec = null, NullDbl = null, NullFlt = null,
            BoxedVal = "", DictVal = null,
        });
        Assert.True(nullOptionals.IsValid);
    }

    [Fact]
    public void BoundCompilerRejectsInvalidBoundsAtCompileTime()
    {
        Assert.Throws<ArgumentException>(() => ((IValidator<Box<string>>)new BadBoundValidator<string>("min:-1")).Validate(new Box<string>("a")));
        Assert.Throws<ArgumentException>(() => ((IValidator<Box<string>>)new BadBoundValidator<string>("max:1.5")).Validate(new Box<string>("a")));
        Assert.Throws<ArgumentException>(() => ((IValidator<Box<IFormFile?>>)new BadBoundValidator<IFormFile?>("min:-1")).Validate(new Box<IFormFile?>(null)));
        Assert.Throws<ArgumentException>(() => ((IValidator<Box<short>>)new BadBoundValidator<short>("min:99999")).Validate(new Box<short>(1)));
        Assert.Throws<ArgumentException>(() => ((IValidator<Box<int>>)new BadBoundValidator<int>("between:1.5,5")).Validate(new Box<int>(2)));
    }

    [Fact]
    public void FormatCompilerCoversTypedMembershipCollectionsAndTypeErrors()
    {
        var guid = Guid.Parse("550e8400-e29b-41d4-a716-446655440000");
        var valid = new FormatPayload(
            Id: guid,
            Kind: SampleKind.Alpha,
            Fallback: "ok",
            Picked: "x",
            Allowed: ["x", "y"],
            Bag: new List<string> { "one", "two" },
            NoBag: new List<string> { "three" },
            DateVal: new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Unspecified),
            DateOffset: new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero),
            Pass: "secret",
            PassCheck: "secret");

        IValidator<FormatPayload> validator = new FormatPayloadValidator(guid);
        Assert.True(validator.Validate(valid).IsValid);

        var invalid = valid with
        {
            Id = Guid.Empty,
            Kind = SampleKind.Beta,
            Fallback = "bad",
            Picked = "z",
            Bag = "not-a-list",
            NoBag = new List<string> { "forbidden" },
            PassCheck = "other",
        };
        Assert.False(validator.Validate(invalid).IsValid);

        var skipped = validator.Validate(valid with { Picked = "", Bag = null, NoBag = null });
        Assert.True(skipped.IsValid);

        Assert.Throws<InvalidOperationException>(() => ((IValidator<Box<int>>)new BadBoundValidator<int>("distinct")).Validate(new Box<int>(1)));
        Assert.Throws<InvalidOperationException>(() => ((IValidator<Box<int>>)new BadBoundValidator<int>("email")).Validate(new Box<int>(1)));
        Assert.Throws<InvalidOperationException>(() => ((IValidator<Box<string>>)new BadBoundValidator<string>("file")).Validate(new Box<string>("a")));
    }

    [Fact]
    public async Task RulePatternAndArgumentValidatorCoverEdgeCases()
    {
        var ok = await DynamicAndComparisonEdgeTests.CheckPairsAsync(
            Token,
            ("re_flags", "HELLO\nworld", @"regex:/^hello.world$/imsx"),
            ("re_hash", "a/b", @"regex:#a\/b#"),
            ("re_raw", "abc", "regex:^abc$"),
            ("php_date", "2026-06-15 at 14:30 +0200", @"date_format:Y-m-d \a\t H:i O"),
            ("rel_after", DateTimeOffset.UtcNow.AddDays(2), "after:tomorrow"),
            ("rel_before", DateTimeOffset.UtcNow.AddDays(-2), "before:yesterday"),
            ("rel_eq", DateTimeOffset.UtcNow.Date, "date_equals:today"),
            ("dbl_big", 1e30, "numeric|min:100"),
            ("dbl_neg", -1e30, "numeric|max:0"),
            ("flt_val", 5.5f, "numeric|between:1,10")).ConfigureAwait(true);
        Assert.False(ok.Fails);

        var nanFail = await DynamicValidator.Make(
            new Dictionary<string, object?> { ["n"] = double.NaN, ["inf"] = double.PositiveInfinity },
            new Dictionary<string, RuleSpec> { ["n"] = "numeric|min:0", ["inf"] = "numeric|max:10" }).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(nanFail.Fails);

        string[] badArgs =
        [
            "min",
            "min:abc",
            "digits:1.5",
            "digits:0",
            "multiple_of:0",
            "between:10,5",
            "decimal:4,2",
            "digits_between:5,2",
            "uuid:9",
            "in:",
            "required_if:other",
            "nonexistent_rule",
        ];
        foreach (var bad in badArgs)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => DynamicValidator.Make(
                new Dictionary<string, object?> { ["v"] = "x", ["other"] = "y" },
                new Dictionary<string, RuleSpec> { ["v"] = bad }).CheckAsync(Token)).ConfigureAwait(true);
        }

        Assert.Throws<InvalidOperationException>(() => ((IValidator<UnknownRuleBox>)new UnknownDescriptorValidator()).Validate(new UnknownRuleBox("x")));
        Assert.Throws<ArgumentException>(() => ((IValidator<BadFieldRefBox>)new BadFieldRefValidator()).Validate(new BadFieldRefBox("x")));
        Assert.Throws<ArgumentException>(() => ((IValidator<BadDateRefBox>)new BadDateRefValidator()).Validate(new BadDateRefBox("x")));
    }

    private enum SampleKind { Alpha = 1, Beta = 2 }

    private sealed record UnknownRuleBox(string Value);

    private sealed record BadFieldRefBox(string Value);

    private sealed record BadDateRefBox(string Value);

    private sealed class UnknownDescriptor() : RuleDescriptor("mystery");

    private sealed class UnknownDescriptorValidator : Validator<UnknownRuleBox>
    {
        protected override void Rules(RuleBuilder<UnknownRuleBox> rules) => rules.Field(x => x.Value, [new UnknownDescriptor()]);
    }

    private sealed class BadFieldRefValidator : Validator<BadFieldRefBox>
    {
        protected override void Rules(RuleBuilder<BadFieldRefBox> rules) => rules.Field(x => x.Value, "required_with:does_not_exist");
    }

    private sealed class BadDateRefValidator : Validator<BadDateRefBox>
    {
        protected override void Rules(RuleBuilder<BadDateRefBox> rules) => rules.Field(x => x.Value, [Rule.Date().After("not_a_field_or_date")]);
    }

    private sealed class BadBoundValidator<TVal>(RuleSpec spec) : Validator<Box<TVal>>
    {
        protected override void Rules(RuleBuilder<Box<TVal>> rules) => rules.Field(x => x.Value, spec);
    }

    private sealed record Box<TVal>(TVal Value);

    private sealed record AllNumericBounds(
        short ShortVal, short? NullShort,
        int IntVal, int? NullInt,
        long LongVal, long? NullLong,
        decimal DecVal, decimal? NullDec,
        double DblVal, double? NullDbl,
        float FltVal, float? NullFlt,
        object? BoxedVal,
        string Text,
        IFormFile? File,
        IReadOnlyList<string> Items,
        string NumText,
        string IntText,
        object? BoxedNum,
        object? BoxedInt,
        object? DictVal);

    private sealed class AllNumericBoundsValidator : Validator<AllNumericBounds>
    {
        protected override void Rules(RuleBuilder<AllNumericBounds> rules)
        {
            const string bound = "min:1|max:10|size:5|between:1,10";
            const string optBound = "nullable|min:1|max:10|between:1,10";
            rules.Field(x => x.ShortVal, bound);
            rules.Field(x => x.NullShort, optBound);
            rules.Field(x => x.IntVal, bound);
            rules.Field(x => x.NullInt, optBound);
            rules.Field(x => x.LongVal, bound);
            rules.Field(x => x.NullLong, optBound);
            rules.Field(x => x.DecVal, bound);
            rules.Field(x => x.NullDec, optBound);
            rules.Field(x => x.DblVal, bound);
            rules.Field(x => x.NullDbl, optBound);
            rules.Field(x => x.FltVal, bound);
            rules.Field(x => x.NullFlt, optBound);
            rules.Field(x => x.BoxedVal, bound);
            rules.Field(x => x.Text, "between:2,5");
            rules.Field(x => x.File, "between:1,4");
            rules.Field(x => x.Items, "between:2,4");
            rules.Field(x => x.NumText, "required|numeric");
            rules.Field(x => x.IntText, "required|integer");
            rules.Field(x => x.BoxedNum, "numeric");
            rules.Field(x => x.BoxedInt, "integer");
            rules.Field(x => x.DictVal, "array:a,b");
        }
    }

    private sealed record FormatPayload(
        Guid Id,
        SampleKind Kind,
        object? Fallback,
        string Picked,
        IReadOnlyList<string> Allowed,
        object? Bag,
        object? NoBag,
        DateTime DateVal,
        DateTimeOffset DateOffset,
        string Pass,
        string PassCheck);

    private sealed class FormatPayloadValidator(Guid allowedId) : Validator<FormatPayload>
    {
        protected override void Rules(RuleBuilder<FormatPayload> rules) =>
            rules.Field(x => x.Id, $"in:{allowedId:D}")
                .Field(x => x.Kind, "in:Alpha|not_in:Beta")
                .Field(x => x.Fallback, "in:ok,yes|not_in:bad")
                .Field(x => x.Picked, "in_array:allowed.*")
                .Field(x => x.Bag, "contains:one")
                .Field(x => x.NoBag, "doesnt_contain:forbidden")
                .Field(x => x.DateVal, "date|after_or_equal:2026-01-01")
                .Field(x => x.DateOffset, "date|before_or_equal:2027-01-01")
                .Field(x => x.Pass, "confirmed:pass_check");
    }
}

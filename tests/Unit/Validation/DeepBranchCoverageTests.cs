using System.Collections;
using System.Reflection;
using FluentValidation;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class DeepBranchCoverageTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CompiledValidatorCoversWhenOtherwiseNestedEachPatchAndDynamicBail()
    {
        var toggle = false;
        IValidator<NestedTreeModel> validator = new NestedTreeValidator(() => toggle);

        var ok = new NestedTreeModel(
            Flag: false,
            Name: "hello",
            Branches: [new NestedBranch(["abcd", "efgh"], [new LeafNode("good")], new PatchField<string>("ok"))]);
        Assert.True((await validator.ValidateAsync(ok, Token).ConfigureAwait(true)).IsValid);

        toggle = true;
        var bad = new NestedTreeModel(
            Flag: true,
            Name: "",
            Branches: [new NestedBranch(["x", "y"], [new LeafNode("x")], new PatchField<string>("x"))]);
        var failed = await validator.ValidateAsync(bad, Token).ConfigureAwait(true);
        Assert.False(failed.IsValid);
    }

    [Fact]
    public async Task EnumRuleCoversAllIntegerTypesNullAndUndefinedValues()
    {
        object?[] validValues =
        [
            null,
            SampleColor.Red,
            "Red",
            (byte)1,
            (sbyte)1,
            (short)1,
            (ushort)1,
            1,
            1u,
            1L,
            1ul,
        ];
        foreach (var val in validValues)
        {
            Assert.False((await ValidateEnumAsync(val).ConfigureAwait(true)).Fails);
        }

        object?[] badValues = ["Unknown", 999, 1.5, new object()];
        foreach (var val in badValues)
        {
            Assert.True((await ValidateEnumAsync(val).ConfigureAwait(true)).Fails);
        }
    }

    private static Task<ValidationResult> ValidateEnumAsync(object? value) =>
        DynamicValidator.Make(
            new Dictionary<string, object?> { ["c"] = value },
            new Dictionary<string, RuleSpec> { ["c"] = [Rule.Enum<SampleColor>()] }).CheckAsync(Token);

    [Fact]
    public async Task RuleCompilerCoversConditionalNullableRequiredExcludeAndAnyOfBail()
    {
        var flag = true;
        var customRan = false;
        IValidator<ConditionalModel> validator = new ConditionalModelValidator(() => flag, () => customRan = true);

        var res1 = await validator.ValidateAsync(new ConditionalModel(null, "", "x", ["ab"]), Token).ConfigureAwait(true);
        Assert.False(res1.IsValid);
        Assert.False(customRan);

        flag = false;
        var res2 = await validator.ValidateAsync(new ConditionalModel(null, "", "x", ["ab"]), Token).ConfigureAwait(true);
        Assert.True(customRan);
        Assert.False(res2.IsValid);

        var dyn = await DynamicValidator.Make(
            new Dictionary<string, object?>
            {
                ["v"] = "ab",
                ["mode"] = "drop",
                ["matrix"] = new object?[] { new object?[] { "a", "b" } },
            },
            new Dictionary<string, RuleSpec>
            {
                ["v"] = [Rule.When(() => flag, "min:5", "max:3")],
                ["matrix"] = [Rule.ForEach([Rule.ForEach("exclude_if:mode,drop|min:3")])],
            }).CheckAsync(Token).ConfigureAwait(true);
        Assert.False(dyn.Fails);
        var validatedMatrix = Assert.IsType<List<object?>>(dyn.Validated()["matrix"]);
        Assert.Empty(Assert.IsType<List<object?>>(validatedMatrix[0]));
    }

    [Fact]
    public async Task DateEncodingCurrentPasswordAndServiceProviderEdgeCases()
    {
        var localNow = DateTime.SpecifyKind(new DateTime(2026, 6, 15, 12, 0, 0), DateTimeKind.Local);
        var fv = new InlineValidator<DateBox>();
        fv.RuleFor(x => x.Dt).Date(d => d.After(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        fv.RuleFor(x => x.NullDate).Date(d => d.Before(new DateOnly(2027, 1, 1)));
        Assert.True((await fv.ValidateAsync(new DateBox(localNow, null), Token).ConfigureAwait(true)).IsValid);
        Assert.True((await fv.ValidateAsync(new DateBox(localNow, new DateOnly(2026, 5, 1)), Token).ConfigureAwait(true)).IsValid);

        var encRes = await DynamicAndComparisonEdgeTests.CheckPairsAsync(
            Token,
            ("nil", null, "encoding:utf-8"),
            ("empty", "", "encoding:utf-8"),
            ("num", 42, "encoding:utf-8"),
            ("prior_fail", "x", "min:5|encoding:utf-8"),
            ("cp_nil", null, "current_password"),
            ("cp_empty", "", "current_password"),
            ("cp_num", 123, "current_password")).ConfigureAwait(true);
        Assert.True(encRes.Fails);
        Assert.Equal(["cp_num", "num", "prior_fail"], [.. encRes.Errors.Keys.Order(StringComparer.Ordinal)]);

        Assert.Throws<ArgumentNullException>(() => new ValidationServiceProvider((Assembly)null!));
    }

    [Fact]
    public async Task FieldAccessorAndStructuralComparerCoverSequencesAndNonDisposableEnumerators()
    {
        var data = new Dictionary<string, object?>
        {
            ["lazy"] = LazyItems("a", "b"),
            ["list"] = new List<string> { "a" },
            ["picked_ok"] = "b",
            ["picked_oob_lazy"] = "b",
            ["picked_oob_list"] = "b",
            ["null_parent"] = null,
            ["date_parent"] = DateTime.UtcNow,
            ["cmp_null_parent"] = "x",
            ["cmp_date_parent"] = "x",
            ["non_disp"] = new object?[] { new NonDisposableSeq("a", "b"), new NonDisposableSeq("a", "b") },
            ["null_in_distinct"] = new object?[] { null, "a", null },
            ["bool_loose"] = new object?[] { true, "true", 1, "1" },
        };
        var rules = new Dictionary<string, RuleSpec>
        {
            ["picked_ok"] = "same:lazy.1",
            ["picked_oob_lazy"] = "same:lazy.99",
            ["picked_oob_list"] = "same:list.99",
            ["cmp_null_parent"] = "same:null_parent.child",
            ["cmp_date_parent"] = "same:date_parent.year",
            ["non_disp"] = "distinct",
            ["null_in_distinct"] = "distinct",
            ["bool_loose"] = "distinct",
        };

        var res = await DynamicValidator.Make(data, rules).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(res.Fails);
        Assert.DoesNotContain("picked_ok", res.Errors.Keys);
        Assert.Contains("picked_oob_lazy", res.Errors.Keys);
        Assert.Contains("picked_oob_list", res.Errors.Keys);
        Assert.Contains("cmp_null_parent", res.Errors.Keys);
        Assert.Contains("cmp_date_parent", res.Errors.Keys);
        Assert.Contains("non_disp", res.Errors.Keys);
        Assert.Contains("null_in_distinct", res.Errors.Keys);
        Assert.Contains("bool_loose", res.Errors.Keys);

        var ipRes = await DynamicAndComparisonEdgeTests.CheckPairsAsync(
            Token,
            ("ip_empty", "", "ip"),
            ("v4_bad", "::1", "ipv4"),
            ("v6_bad", "127.0.0.1", "ipv6"),
            ("v4_ok", "127.0.0.1", "ipv4"),
            ("v6_ok", "::1", "ipv6"),
            ("wild_distinct", new object?[] { null, "A", "a" }, "distinct:ignore_case")).ConfigureAwait(true);
        Assert.Equal(["v4_bad", "v6_bad", "wild_distinct"], [.. ipRes.Errors.Keys.Order(StringComparer.Ordinal)]);
    }

    private static IEnumerable<string> LazyItems(params string[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }
    }

    private enum SampleColor { Red = 1, Blue = 2 }

    private sealed class NonDisposableSeq(params object?[] items) : IEnumerable
    {
        public IEnumerator GetEnumerator() => new SimpleEnumerator(items);

        private sealed class SimpleEnumerator(object?[] items) : IEnumerator
        {
            private int index = -1;
            public object? Current => items[index];
            public bool MoveNext() => ++index < items.Length;
            public void Reset() => index = -1;
        }
    }

    private sealed record DateBox(DateTime Dt, DateOnly? NullDate);

    private sealed record LeafNode(string Label);

    private sealed record NestedBranch(List<string> Tags, List<LeafNode> Leaves, PatchField<string> Note);

    private sealed record NestedTreeModel(bool Flag, string Name, List<NestedBranch> Branches);

    private sealed class NestedTreeValidator : Validator<NestedTreeModel>
    {
        private readonly Func<bool> toggle;

        public NestedTreeValidator(Func<bool> toggle)
        {
            this.toggle = toggle;
            StopOnFirstFailure = true;
        }

        protected override void Rules(RuleBuilder<NestedTreeModel> rules) =>
            rules.When(m => m.Flag,
                    then => then.Field(x => x.Name, "required|min:3"),
                    otherwise => otherwise.Field(x => x.Name, "min:2"))
                .Field(x => (object)x.Name, "required")
                .Field(x => x.Name.Trim(), "min:0")
                .Each(x => x.Branches, branch => branch
                    .Each(c => c.Tags, [Rule.When(toggle, "bail"), "min:3"])
                    .Patch(c => c.Note, [Rule.When(toggle, "bail"), "min:2"]));
    }

    private sealed record ConditionalModel(string? Optional, string Text, string BranchVal, List<string> Items);

    private sealed class ConditionalModelValidator(Func<bool> flag, Action onCustom) : Validator<ConditionalModel>
    {
        protected override void Rules(RuleBuilder<ConditionalModel> rules) =>
            rules.Field(x => x.Optional, [Rule.When(flag, "nullable"), Rule.Custom((_, _, _) => onCustom())])
                .Field(x => x.Text, [Rule.When(flag, "required"), Rule.When(false, "min:10", "min:3")])
                .Field(x => x.BranchVal, [Rule.AnyOf([Rule.When(flag, "bail"), "min:5"], "integer")])
                .Each(x => x.Items, "bail|min:3");
    }
}

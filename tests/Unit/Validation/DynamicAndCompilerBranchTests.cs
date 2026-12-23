using System.Collections;
using FluentValidation;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class DynamicAndCompilerBranchTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DynamicValidatorCoversStopOnFirstWildcardsDistinctAndGuards()
    {
        Assert.Throws<ArgumentNullException>(() => DynamicValidator.Make(null!, new Dictionary<string, RuleSpec>()));
        Assert.Throws<ArgumentNullException>(() => DynamicValidator.Make(new Dictionary<string, object?>(), null!));

        var ht = new Hashtable { ["k"] = "x" };
        var data = new Dictionary<string, object?>
        {
            ["tags"] = new object?[] { "a", "a", "b" },
            ["not_seq"] = "scalar",
            ["bad_date"] = 12345,
            ["for_each_nil"] = null,
            ["for_each_str"] = "nope",
            ["for_each_stop"] = new object?[] { "x", "y" },
            ["nested"] = new object?[] { ht, "not_dict" },
            ["filled_empty"] = "",
            ["miss_ok"] = "present-but-cond-false",
            ["trigger"] = "off",
        };
        var rules = new Dictionary<string, RuleSpec>
        {
            ["tags.*"] = "distinct|min:2",
            ["not_seq"] = "distinct",
            ["bad_date"] = "date",
            ["sometimes_absent"] = "sometimes|required",
            ["for_each_nil"] = [Rule.ForEach("min:3")],
            ["for_each_str"] = [Rule.ForEach("min:3")],
            ["for_each_stop"] = [Rule.ForEach("min:3")],
            ["nested.*.k"] = "min:3",
            ["filled_absent"] = "filled",
            ["filled_empty"] = "filled",
            ["miss_ok"] = "missing_if:trigger,on|missing_unless:trigger,off|missing_with:absent_a|missing_with_all:trigger,absent_a",
        };
        var messages = new Dictionary<string, string>
        {
            ["tags.*.distinct"] = "Dup at :attribute",
            ["not_seq.distinct"] = "Not array :attribute",
        };

        var res = await DynamicValidator.Make(data, rules, messages).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(res.Fails);
        Assert.Contains("tags.0", res.Errors.Keys);
        Assert.Contains("not_seq", res.Errors.Keys);
        Assert.Contains("bad_date", res.Errors.Keys);
        Assert.Contains("for_each_str", res.Errors.Keys);
        Assert.Contains("nested.0.k", res.Errors.Keys);
        Assert.Contains("filled_empty", res.Errors.Keys);
        Assert.DoesNotContain("sometimes_absent", res.Errors.Keys);
        Assert.DoesNotContain("for_each_nil", res.Errors.Keys);
        Assert.DoesNotContain("filled_absent", res.Errors.Keys);
        Assert.DoesNotContain("miss_ok", res.Errors.Keys);

        var stopped = await DynamicValidator.Make(
            new Dictionary<string, object?> { ["items"] = new object?[] { "x", "y" }, ["tags"] = new object?[] { "a", "a" } },
            new Dictionary<string, RuleSpec> { ["items"] = [Rule.ForEach("min:3")], ["tags.*"] = "distinct" })
            .StopOnFirstFailure()
            .CheckAsync(Token).ConfigureAwait(true);
        Assert.True(stopped.Fails);
        Assert.Single(stopped.Errors);
    }

    [Fact]
    public async Task CompilersAndPatternsCoverRemainingEdgeBranches()
    {
        var data = new Dictionary<string, object?>
        {
            ["list_ok"] = new List<string> { "a" },
            ["list_nil"] = null,
            ["list_dict"] = new Dictionary<string, object?> { ["a"] = 1 },
            ["list_str"] = "abc",
            ["str_nil"] = null,
            ["str_num"] = 42,
            ["num_empty"] = "",
            ["int_empty"] = "",
            ["arr_int"] = 99,
            ["in_nil"] = null,
            ["in_empty"] = "",
            ["in_arr_str"] = "a",
            ["str_pool"] = "not-an-array",
            ["contains_int"] = 5,
            ["big_a"] = 1e30,
            ["big_b"] = 1e29,
            ["bad_sibling_date"] = "not-a-date",
            ["date_vs_bad"] = "2026-01-01",
            ["date_blank"] = "   ",
            ["unclosed_re"] = "/abc",
            ["unknown_flag_re"] = "abc",
            ["gt_a"] = 10,
            ["gt_b"] = 5,
            ["pass"] = "secret",
            ["pass_confirmation"] = "secret",
        };
        var rules = new Dictionary<string, RuleSpec>
        {
            ["list_ok"] = "list",
            ["list_nil"] = "list",
            ["list_dict"] = "list",
            ["list_str"] = "list",
            ["str_nil"] = "string",
            ["str_num"] = "string",
            ["num_empty"] = "numeric",
            ["int_empty"] = "integer",
            ["arr_int"] = "array:a",
            ["in_nil"] = "in:a,b",
            ["in_empty"] = "not_in:a,b",
            ["in_arr_str"] = "in_array:str_pool",
            ["contains_int"] = "contains:a",
            ["big_a"] = "numeric|gt:big_b",
            ["date_vs_bad"] = "after:bad_sibling_date",
            ["date_blank"] = "date",
            ["unclosed_re"] = "regex:/abc",
            ["unknown_flag_re"] = "regex:/abc/z",
            ["gt_a"] = "gt:gt_b",
            ["pass"] = "confirmed",
        };
        var attrs = new Dictionary<string, string> { ["gt_b"] = "Lower Bound" };

        var res = await DynamicValidator.Make(data, rules, attributes: attrs).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(res.Fails);
        Assert.DoesNotContain("list_ok", res.Errors.Keys);
        Assert.DoesNotContain("list_nil", res.Errors.Keys);
        Assert.Contains("list_dict", res.Errors.Keys);
        Assert.Contains("list_str", res.Errors.Keys);
        Assert.DoesNotContain("str_nil", res.Errors.Keys);
        Assert.Contains("str_num", res.Errors.Keys);
        Assert.DoesNotContain("num_empty", res.Errors.Keys);
        Assert.DoesNotContain("int_empty", res.Errors.Keys);
        Assert.Contains("arr_int", res.Errors.Keys);
        Assert.DoesNotContain("in_nil", res.Errors.Keys);
        Assert.DoesNotContain("in_empty", res.Errors.Keys);
        Assert.Contains("in_arr_str", res.Errors.Keys);
        Assert.Contains("contains_int", res.Errors.Keys);
        Assert.DoesNotContain("big_a", res.Errors.Keys);
        Assert.Contains("date_vs_bad", res.Errors.Keys);
        Assert.Contains("date_blank", res.Errors.Keys);
        Assert.DoesNotContain("unclosed_re", res.Errors.Keys);
        Assert.DoesNotContain("unknown_flag_re", res.Errors.Keys);
        Assert.DoesNotContain("gt_a", res.Errors.Keys);
        Assert.DoesNotContain("pass", res.Errors.Keys);

        IValidator<TypedEdgeModel> typed = new TypedEdgeValidator();
        Assert.True((await typed.ValidateAsync(new TypedEdgeModel(5, null, new Dictionary<string, object?> { ["k"] = "v" }, "v"), Token).ConfigureAwait(true)).IsValid);
        Assert.False((await typed.ValidateAsync(new TypedEdgeModel(99, null, new Dictionary<string, object?> { ["k"] = "v" }, "wrong"), Token).ConfigureAwait(true)).IsValid);
    }

    private sealed record TypedEdgeModel(
        int? NullableNum,
        string? EmptyText,
        Dictionary<string, object?> Bag,
        string Target);

    private sealed class TypedEdgeValidator : Validator<TypedEdgeModel>
    {
        protected override void Rules(RuleBuilder<TypedEdgeModel> rules) =>
            rules.Field(x => x.NullableNum, "in:5,not_an_int")
                .Field(x => x.EmptyText, "numeric|integer")
                .Field(x => x.Target, "same:bag.k");
    }
}

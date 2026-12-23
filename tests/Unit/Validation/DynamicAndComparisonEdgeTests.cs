using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class DynamicAndComparisonEdgeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DynamicPresenceEvaluatorCoversAllPresentAndMissingVariants()
    {
        var baseData = new Dictionary<string, object?>
        {
            ["mode"] = "pro",
            ["a"] = "val",
            ["b"] = "val2",
            ["present_if_ok"] = null,
            ["present_unless_ok"] = null,
            ["present_with_ok"] = null,
            ["present_with_all_ok"] = null,
            ["missing_if_bad"] = "x",
            ["missing_unless_bad"] = "x",
            ["missing_with_bad"] = "x",
            ["missing_with_all_bad"] = "x",
        };
        var rules = new Dictionary<string, RuleSpec>
        {
            ["present_if_ok"] = "present_if:mode,pro",
            ["present_if_bad"] = "present_if:mode,pro",
            ["present_unless_ok"] = "present_unless:mode,free",
            ["present_unless_bad"] = "present_unless:mode,free",
            ["present_with_ok"] = "present_with:a,missing_key",
            ["present_with_bad"] = "present_with:a,missing_key",
            ["present_with_all_ok"] = "present_with_all:a,b",
            ["present_with_all_bad"] = "present_with_all:a,b",
            ["missing_if_ok"] = "missing_if:mode,pro",
            ["missing_if_bad"] = "missing_if:mode,pro",
            ["missing_unless_ok"] = "missing_unless:mode,free",
            ["missing_unless_bad"] = "missing_unless:mode,free",
            ["missing_with_ok"] = "missing_with:a,missing_key",
            ["missing_with_bad"] = "missing_with:a,missing_key",
            ["missing_with_all_ok"] = "missing_with_all:a,b",
            ["missing_with_all_bad"] = "missing_with_all:a,b",
        };
        var messages = new Dictionary<string, string>
        {
            ["present_if_bad.present_if"] = "Custom {PropertyName} required.",
        };

        var result = await DynamicValidator.Make(baseData, rules, messages).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(result.Fails);
        Assert.Contains("present_if_bad", result.Errors.Keys);
        Assert.Contains("Custom present if bad required.", result.Errors["present_if_bad"][0], StringComparison.Ordinal);
        Assert.Contains("present_unless_bad", result.Errors.Keys);
        Assert.Contains("present_with_bad", result.Errors.Keys);
        Assert.Contains("present_with_all_bad", result.Errors.Keys);
        Assert.Contains("missing_if_bad", result.Errors.Keys);
        Assert.Contains("missing_unless_bad", result.Errors.Keys);
        Assert.Contains("missing_with_bad", result.Errors.Keys);
        Assert.Contains("missing_with_all_bad", result.Errors.Keys);
        Assert.DoesNotContain("present_if_ok", result.Errors.Keys);
        Assert.DoesNotContain("missing_if_ok", result.Errors.Keys);
    }

    [Fact]
    public async Task DynamicDataNormalizerHandlesJsonNodesJsonElementsAndHashtables()
    {
        using var doc = JsonDocument.Parse("""{"big":1e300,"dec":12.34,"i":7,"t":true,"f":false,"n":null,"arr":[1,2]}""");
        var nodeObj = new JsonObject
        {
            ["s"] = JsonValue.Create("hello"),
            ["t"] = JsonValue.Create(true),
            ["f"] = JsonValue.Create(false),
            ["i"] = JsonValue.Create(42),
            ["l"] = JsonValue.Create(42L),
            ["d"] = JsonValue.Create(3.5m),
            ["dbl"] = JsonValue.Create(2.5d),
            ["sh"] = JsonValue.Create((short)9),
            ["nil"] = null,
            ["parsed"] = JsonNode.Parse("{\"k\":1}"),
            ["arr"] = new JsonArray(JsonValue.Create("a"), null),
        };
        var ht = new Hashtable { ["k"] = "v" };
        var data = new Dictionary<string, object?>
        {
            ["node"] = nodeObj,
            ["elem"] = doc.RootElement.Clone(),
            ["ht"] = ht,
        };
        var rules = new Dictionary<string, RuleSpec>
        {
            ["node.s"] = "required|string",
            ["node.t"] = "boolean",
            ["node.f"] = "boolean",
            ["node.i"] = "integer",
            ["node.l"] = "integer",
            ["node.d"] = "numeric",
            ["node.dbl"] = "numeric",
            ["node.sh"] = "integer",
            ["node.parsed.k"] = "integer",
            ["node.arr.0"] = "string",
            ["elem.big"] = "numeric",
            ["elem.dec"] = "numeric",
            ["elem.i"] = "integer",
            ["elem.t"] = "boolean",
            ["elem.f"] = "boolean",
            ["elem.arr.0"] = "integer",
            ["ht.k"] = "required|string",
        };

        var result = await DynamicValidator.Make(data, rules).CheckAsync(Token).ConfigureAwait(true);
        Assert.False(result.Fails);
        var validated = result.Validated();
        Assert.NotNull(validated["node"]);
        Assert.NotNull(validated["ht"]);
    }

    [Fact]
    public async Task StructuralValueComparerHandlesContainersStrictIgnoreCaseAndScalars()
    {
        var dictA = new Dictionary<string, object?> { ["k"] = "Val", ["n"] = 1 };
        var dictB = new Dictionary<string, object?> { ["k"] = "val", ["n"] = 1 };
        var dictDiff = new Dictionary<string, object?> { ["k"] = "val", ["other"] = 1 };
        var dictShort = new Dictionary<string, object?> { ["k"] = "val" };
        var ht = new Hashtable { ["k"] = "Val", ["n"] = 1 };

        var dupDict = await DynamicValidator.Make(
            new Dictionary<string, object?>
            {
                ["items"] = new object?[] { dictA, dictB },
                ["strict_items"] = new object?[] { dictA, dictB },
                ["distinct_dicts"] = new object?[] { dictA, dictDiff, dictShort, "scalar" },
                ["seqs"] = new object?[] { new object[] { 1, 2 }, new object[] { 1, 2 } },
                ["diff_seqs"] = new object?[] { new object[] { 1, 2 }, new object[] { 1, 2, 3 }, new object[] { 1, 9 }, "scalar" },
                ["strict_scalars"] = new object?[] { "Abc", "abc", 1, "1", true, false, 0.0, null, ht },
                ["zero_dup"] = new object?[] { 0.0, -0.0 },
            },
            new Dictionary<string, RuleSpec>
            {
                ["items"] = "distinct:ignore_case",
                ["strict_items"] = "distinct:strict",
                ["distinct_dicts"] = "distinct",
                ["seqs"] = "distinct",
                ["diff_seqs"] = "distinct",
                ["strict_scalars"] = "distinct:strict",
                ["zero_dup"] = "distinct",
            }).CheckAsync(Token).ConfigureAwait(true);

        Assert.True(dupDict.Fails);
        Assert.Equal(["items", "seqs", "zero_dup"], [.. dupDict.Errors.Keys.Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public async Task NamedFieldComparisonValidatorComparesFilesStringsSequencesAndMissingFields()
    {
        var small = new FormFile(new MemoryStream(new byte[4]), 0, 4, "s", "s.bin");
        var large = new FormFile(new MemoryStream(new byte[16]), 0, 16, "l", "l.bin");

        var ok = await DynamicValidator.Make(
            new Dictionary<string, object?>
            {
                ["small_file"] = small,
                ["large_file"] = large,
                ["short_str"] = "ab",
                ["long_str"] = "abcdef",
                ["few_items"] = LazySeq(2),
                ["many_items"] = LazySeq(4),
                ["same_a"] = "hello",
                ["same_b"] = "hello",
                ["diff_a"] = "hello",
            },
            new Dictionary<string, RuleSpec>
            {
                ["large_file"] = "gt:small_file|gte:small_file",
                ["small_file"] = "lt:large_file|lte:large_file",
                ["long_str"] = "gt:short_str|gte:short_str",
                ["short_str"] = "lt:long_str|lte:long_str",
                ["many_items"] = "gt:few_items|gte:few_items",
                ["few_items"] = "lt:many_items|lte:many_items",
                ["same_a"] = "same:same_b",
                ["diff_a"] = "different:nonexistent",
            }).CheckAsync(Token).ConfigureAwait(true);
        Assert.False(ok.Fails);

        var bad = await CheckPairsAsync(
            Token,
            ("mismatch", "abc", "gt:num"),
            ("num", 5, "numeric"),
            ("missing_cmp", 5, "gt:does_not_exist"),
            ("empty_same", "", "same:num")).ConfigureAwait(true);
        Assert.Equal(["mismatch", "missing_cmp"], [.. bad.Errors.Keys.Order(StringComparer.Ordinal)]);
    }

    internal static Task<ValidationResult> CheckPairsAsync(
        CancellationToken token,
        params (string Key, object? Value, RuleSpec Rule)[] entries)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal);
        foreach (var (key, value, rule) in entries)
        {
            data[key] = value;
            rules[key] = rule;
        }

        return DynamicValidator.Make(data, rules).CheckAsync(token);
    }

    [Fact]
    public void FieldAccessorResolvesNestedObjectsPatchFieldsAndDynamicContainers()
    {
        var model = new NestedModel(
            Meta: new Dictionary<string, object?> { ["key"] = "val" },
            Items: [new ChildItem("first"), new ChildItem("second")],
            OptionalNote: default,
            SetNote: new PatchField<string>("present"),
            Stamp: DateTime.UtcNow,
            Target: "present");

        IValidator<NestedModel> validator = new NestedModelValidator();
        Assert.True(validator.Validate(model).IsValid);

        var bad = validator.Validate(model with { Target = "other" });
        Assert.False(bad.IsValid);
    }

    private static IEnumerable<int> LazySeq(int count)
    {
        for (var i = 0; i < count; i++)
        {
            yield return i;
        }
    }

    private sealed record ChildItem(string Name);

    private sealed record NestedModel(
        Dictionary<string, object?> Meta,
        ChildItem[] Items,
        PatchField<string> OptionalNote,
        PatchField<string> SetNote,
        DateTime Stamp,
        string Target);

    private sealed class NestedModelValidator : Validator<NestedModel>
    {
        protected override void Rules(RuleBuilder<NestedModel> rules) =>
            rules.Field(x => x.Target, "same:set_note|different:optional_note|required_with:meta.key,items.*.name");
    }
}

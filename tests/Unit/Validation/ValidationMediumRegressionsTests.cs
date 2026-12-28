using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;
using Microsoft.OpenApi;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

// Keep the timing check clear of other validation workloads and changes to the shared defaults.
[Collection(PasswordRuleDefaultsGroup.Name)]
public sealed class ValidationMediumRegressionsTests
{
    public ValidationMediumRegressionsTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task MessageFormatterReplacesValuesBeforeValueAndPopulatesDateConstraint()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["role"] = "x",
            ["when"] = "2020-01-01",
        };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["role"] = "in:a,b",
            ["when"] = [Rule.Date().After("2025-01-01")],
        };
        var messages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["role.in"] = "Allowed :values only.",
            ["when.after"] = "Must be after :date.",
        };
        var result = await DynamicValidator.Make(data, rules, messages).CheckAsync(ct);

        Assert.Equal(["Allowed a, b only."], result.Errors["role"]);
        Assert.Equal(["Must be after 2025-01-01."], result.Errors["when"]);
    }

    [Fact]
    public void RuleParserPreservesLiteralBackslashesInUnquotedParameters()
    {
        var parsed = RuleParser.Parse(@"date_format:Y-m-d\TH:i:s|starts_with:App\Models");
        Assert.Equal(2, parsed.Count);
        Assert.Equal(@"Y-m-d\TH:i:s", Assert.Single(parsed[0].Parameters));
        Assert.Equal(@"App\Models", Assert.Single(parsed[1].Parameters));
    }

    [Fact]
    public async Task PhpDateTokensSupportMonthAbbreviationAndOffsetWithoutColon()
    {
        var ct = TestContext.Current.CancellationToken;
        var pass = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["short_date"] = "05 Jan 2024",
                ["iso_offset"] = "2024-01-05T12:30:00+0200",
            },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
            {
                ["short_date"] = "date_format:d M Y",
                ["iso_offset"] = @"date_format:Y-m-d\TH:i:sO",
            }).CheckAsync(ct);
        Assert.True(pass.IsValid);

        var fail = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["short_date"] = "05 1 2024" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["short_date"] = "date_format:d M Y" }).CheckAsync(ct);
        Assert.True(fail.Fails);
    }

    [Fact]
    public async Task OptionalEmptyStringsSkippedConsistentlyInTypedValidator()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<OptionalStringsModel> validator = new OptionalStringsValidator();
        var result = await validator.ValidateAsync(new OptionalStringsModel("", "", "", "", ""), ct);
        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task DynamicNullPresenceHandledAccuratelyForPresentMissingAndFilled()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal) { ["a"] = null, ["b"] = 1 };
        var presentOk = await DynamicValidator.Make(data, new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["a"] = "present|present_if:b,1",
        }).CheckAsync(ct);
        Assert.True(presentOk.IsValid);

        var missingAndFilledFail = await DynamicValidator.Make(data, new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["a"] = "missing|missing_if:b,1|filled",
        }).CheckAsync(ct);
        Assert.True(missingAndFilledFail.Fails);
        Assert.Equal(3, missingAndFilledFail.Errors["a"].Length);
    }

    [Fact]
    public async Task DynamicForEachReportsErrorsOnIndexedKeys()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal) { ["tags"] = new object?[] { "ok", "123" } };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["tags"] = [Rule.ForEach("alpha")] };
        var result = await DynamicValidator.Make(data, rules).CheckAsync(ct);

        Assert.True(result.Fails);
        Assert.True(result.Errors.ContainsKey("tags.1"));
        Assert.False(result.Errors.ContainsKey("tags"));
    }

    [Fact]
    public async Task NumericTypesAndNumericEqualityWorkAcrossClrTypes()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["int_dec"] = 5,
            ["dbl_dec"] = 1.5d,
            ["str_mult"] = "10",
            ["short_mult"] = (short)10,
            ["t"] = 1.0m,
            ["dep"] = "",
        };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["int_dec"] = "decimal:0,2",
            ["dbl_dec"] = "decimal:1",
            ["str_mult"] = "multiple_of:5",
            ["short_mult"] = "multiple_of:5",
            ["dep"] = "required_if:t,1",
        };
        var result = await DynamicValidator.Make(data, rules).CheckAsync(ct);
        Assert.True(result.Fails);
        Assert.Equal(["dep"], result.Errors.Keys.ToArray());
    }

    [Fact]
    public async Task JsonObjectNormalizationAndSparseValidatedListsWithoutNullPadding()
    {
        var ct = TestContext.Current.CancellationToken;
        var json = new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["id"] = 1 },
                new JsonObject { ["id"] = 2, ["note"] = "hi" }),
        };
        var data = new Dictionary<string, object?>(StringComparer.Ordinal) { ["payload"] = json };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["payload.items.*.note"] = "string",
        };
        var validated = await DynamicValidator.Make(data, rules).ValidateAsync(ct);
        var payload = Assert.IsType<Dictionary<string, object?>>(validated["payload"]);
        var items = Assert.IsType<List<object?>>(payload["items"]);
        var only = Assert.IsType<Dictionary<string, object?>>(Assert.Single(items));
        Assert.Equal("hi", only["note"]);
    }

    [Fact]
    public void SqlIdentifiersRejectTrailingNewlines()
    {
        Assert.Throws<ArgumentException>(() => Rule.Exists("users\n"));
        Assert.Throws<ArgumentException>(() => Rule.Unique("users", "email\n"));
    }

    [Fact]
    public async Task LargeDynamicListValidatesInLinearTime()
    {
        var ct = TestContext.Current.CancellationToken;
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["rows.*.id"] = "integer" };

        const int smallCount = 2_000;
        const int largeCount = 16_000;
        var smallPayload = CreateRowsPayload(smallCount);
        var largePayload = CreateRowsPayload(largeCount);

        // Warm up JIT and caches before measuring so the small run is not skewed by first-call overhead.
        await MeasureAsync(CreateRowsPayload(100), rules, ct);

        // Other work on the machine only ever adds time, so the fastest of several runs is the closest to the real cost.
        // The small list runs 8 times in a row, so that both sizes take equally long and other work interrupts them equally often.
        var small = new List<(TimeSpan Time, long Bytes)>();
        var large = new List<(TimeSpan Time, long Bytes)>();
        // A busy machine can disturb all of the first 5 runs, so up to 20 more follow until the times are clear.
        // A ratio of 32 or more is no disturbance, so 3 runs are enough to fail.
        for (var run = 0; run < 5 || (run < 25 && TimeRatio() >= 16d); run++)
        {
            small.Add(await MeasureAsync(smallPayload, rules, ct, times: largeCount / smallCount));
            large.Add(await MeasureAsync(largePayload, rules, ct));
            if (run >= 2 && TimeRatio() >= 32d)
                break;
        }

        // 8x input costs ~8x for O(n) and ~64x for O(n^2). Allocations do not depend on the load of the machine, so their limit is tight.
        // Time also finds a form that scans the list again for each item without allocating.
        var bytesRatio = (double)large.Min(static run => run.Bytes) / small.Min(static run => run.Bytes);
        var timeRatio = TimeRatio();
        Assert.True(bytesRatio < 12d, $"Expected linear allocations (8x input), but {largeCount} rows allocate {bytesRatio:F1}x the bytes of {smallCount}.");
        Assert.True(timeRatio < 16d, $"Expected linear-time validation (8x input), but {largeCount} rows take {timeRatio:F1}x the time of {smallCount}.");

        double TimeRatio() => large.Min(static run => run.Time) / small.Min(static run => run.Time);
    }

    /// <summary>Returns the average cost of one validation.</summary>
    private static async Task<(TimeSpan Time, long Bytes)> MeasureAsync(
        Dictionary<string, object?> payload, Dictionary<string, RuleSpec> rules, CancellationToken ct, int times = 1)
    {
        var validations = new Task<IReadOnlyDictionary<string, object?>>[times];
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < times; i++) validations[i] = DynamicValidator.Make(payload, rules).ValidateAsync(ct);
        var time = Stopwatch.GetElapsedTime(start);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;

        Assert.True(Array.TrueForAll(validations, static validation => validation.IsCompleted), "The validation left the thread, so this test cannot measure it.");
        var expected = ((object?[])payload["rows"]!).Length;
        foreach (var validated in await Task.WhenAll(validations).ConfigureAwait(false))
            Assert.Equal(expected, Assert.IsType<List<object?>>(validated["rows"]).Count);
        return (time / times, bytes / times);
    }

    private static Dictionary<string, object?> CreateRowsPayload(int count)
    {
        var rows = new object?[count];
        for (var i = 0; i < count; i++)
        {
            rows[i] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = i };
        }
        return new Dictionary<string, object?>(StringComparer.Ordinal) { ["rows"] = rows };
    }

    [Fact]
    public async Task RegexFlagsOmitIncompatibleOpenApiPatternAndGetterCacheReusesDelegate()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<RegexModel> validator = new RegexModelValidator();
        Assert.True((await validator.ValidateAsync(new RegexModel("ABC", "abc"), ct)).IsValid);

        var descriptor = validator.CreateDescriptor();
        var ciSchema = new OpenApiSchema { Type = JsonSchemaType.String };
        foreach (var v in descriptor.GetValidatorsForMember("case_insensitive")) ValidationSchemaBounds.Apply(ciSchema, v.Validator);
        Assert.Null(ciSchema.Pattern);

        var csSchema = new OpenApiSchema { Type = JsonSchemaType.String };
        foreach (var v in descriptor.GetValidatorsForMember("case_sensitive")) ValidationSchemaBounds.Apply(csSchema, v.Validator);
        Assert.Equal("^[a-z]+$", csSchema.Pattern);

        var g1 = PropertyGetterCache.GetOrCompile<RegexModel, string>(static x => x.CaseSensitive);
        var g2 = PropertyGetterCache.GetOrCompile<RegexModel, string>(static x => x.CaseSensitive);
        Assert.Same(g1, g2);
    }

    private sealed record OptionalStringsModel(string MinVal, string SizeVal, string BetweenVal, string NumericVal, string IntVal);

    private sealed class OptionalStringsValidator : Validator<OptionalStringsModel>
    {
        protected override void Rules(RuleBuilder<OptionalStringsModel> rules) =>
            rules.Field(x => x.MinVal, "min:5")
                .Field(x => x.SizeVal, "size:5")
                .Field(x => x.BetweenVal, "between:3,5")
                .Field(x => x.NumericVal, "numeric")
                .Field(x => x.IntVal, "integer");
    }

    private sealed record RegexModel(string CaseInsensitive, string CaseSensitive);

    private sealed class RegexModelValidator : Validator<RegexModel>
    {
        protected override void Rules(RuleBuilder<RegexModel> rules)
        {
            rules.Field(x => x.CaseInsensitive, "regex:/^[a-z]+$/i");
            rules.Field(x => x.CaseSensitive, "regex:/^[a-z]+$/");
        }
    }
}

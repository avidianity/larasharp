using System.Collections;
using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class StructuralAndImageHeaderBranchTests
{
    public StructuralAndImageHeaderBranchTests() =>
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ImageHeaderCoversTruncatedMetadataMarkersAndMaxHeaderSize()
    {
        byte[] truncatedMarkers = [0xE0, 0xDB, 0xC4, 0xDD, 0xFE, 0xAA];
        foreach (var marker in truncatedMarkers)
        {
            var small = MakeJpegFile([0xFF, 0xD8, 0xFF, marker, 0x00, 0x20, 0x00]);
            var res = await DynamicValidator.Make(
                new Dictionary<string, object?> { ["img"] = small },
                new Dictionary<string, RuleSpec> { ["img"] = "image" }).CheckAsync(Token).ConfigureAwait(true);
            Assert.True(res.Fails);
        }

        var maxBuf = new byte[65536];
        maxBuf[0] = 0xFF;
        maxBuf[1] = 0xD8;
        maxBuf[2] = 0xFF;
        maxBuf[3] = 0xE1;
        maxBuf[4] = 0xFF;
        maxBuf[5] = 0xFF;
        var validTrunc = await DynamicValidator.Make(
            new Dictionary<string, object?> { ["img"] = MakeJpegFile(maxBuf) },
            new Dictionary<string, RuleSpec> { ["img"] = "image" }).CheckAsync(Token).ConfigureAwait(true);
        Assert.False(validTrunc.Fails);

        var shortSof = MakeJpegFile([0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x04, 0x01, 0x02]);
        var afterSegBad = MakeJpegFile([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0x12, 0x34]);
        var badRes = await DynamicValidator.Make(
            new Dictionary<string, object?> { ["sof"] = shortSof, ["bad"] = afterSegBad },
            new Dictionary<string, RuleSpec> { ["sof"] = "image", ["bad"] = "image" }).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(badRes.Fails);
        Assert.Contains("sof", badRes.Errors.Keys);
        Assert.Contains("bad", badRes.Errors.Keys);
    }

    [Fact]
    public async Task TypedValidatorCoversStructuralComparerAndFieldAccessorDictionaryVariants()
    {
        var ht1 = new Hashtable { ["k"] = "v" };
        var ht2 = new Hashtable { ["k"] = "v" };
        var rw1 = new MutableOnlyDict { ["k"] = "v" };
        var rw2 = new MutableOnlyDict { ["k"] = "other" };

        IValidator<DictContainerModel> validator = new DictContainerValidator();
        var model = new DictContainerModel(
            Ht: ht1,
            Rw: rw1,
            TargetHt: "v",
            TargetRw: "v",
            TargetNull: "x",
            NullParent: null,
            DateParent: DateTime.UtcNow,
            TargetDate: "x",
            DistinctBag: [ht1, ht2, rw1, rw2, new List<int> { 1 }, new List<int> { 1, 2 }, false, null, "1", 1],
            StrictBag: [ht1, rw1, "a", 1]);

        var res = await validator.ValidateAsync(model, Token).ConfigureAwait(true);
        Assert.False(res.IsValid);
        Assert.Contains(res.Errors, e => e.PropertyName == "distinct_bag");
        Assert.DoesNotContain(res.Errors, e => e.PropertyName == "target_ht");
        Assert.DoesNotContain(res.Errors, e => e.PropertyName == "target_rw");
    }

    [Fact]
    public async Task TypedValidatorCoversObjectBoundsInArrayAndForEachEdgeBranches()
    {
        IValidator<ObjectRulesModel> validator = new ObjectRulesValidator();

        var emptyOk = await validator.ValidateAsync(
            new ObjectRulesModel(null, "", "", "", "", "", null, "", [], new List<int> { 1, 2 }),
            Token).ConfigureAwait(true);
        Assert.True(emptyOk.IsValid);

        var valuesOk = await validator.ValidateAsync(
            new ObjectRulesModel(5, "a", "x", "p", "12.5", "42", "https://example.com", "ok", ["p"], new List<int> { 5, 6 }),
            Token).ConfigureAwait(true);
        Assert.True(valuesOk.IsValid);

        var bad = await validator.ValidateAsync(
            new ObjectRulesModel(99, "bad", "a", "missing", "nope", "1.5", "http://example.com", "bad", ["p"], 123),
            Token).ConfigureAwait(true);
        Assert.False(bad.IsValid);
    }

    [Fact]
    public async Task TypedValidatorCoversExclusionsNestedWhenAndRemainingPresenceRules()
    {
        var outer = true;
        var inner = true;
        IValidator<ExclusionAndPresenceModel> validator = new ExclusionAndPresenceValidator(() => outer, () => inner);

        var ok = await validator.ValidateAsync(
            new ExclusionAndPresenceModel("go", true, false, null, "present", "ok", "ok", "ok", "ok", null, "x", "x", "x", "x"),
            Token).ConfigureAwait(true);
        Assert.True(ok.IsValid);

        outer = false;
        inner = false;
        var bad = await validator.ValidateAsync(
            new ExclusionAndPresenceModel("stop", true, false, "blocked", null, null, null, null, null, "x", "x", "x", "x", "x"),
            Token).ConfigureAwait(true);
        Assert.False(bad.IsValid);
    }

    private static FormFile MakeJpegFile(byte[] bytes) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "img", "test.jpg")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/jpeg",
        };

    private sealed class MutableOnlyDict : IDictionary<string, object?>
    {
        private readonly Dictionary<string, object?> inner = new(StringComparer.Ordinal);
        public object? this[string key] { get => inner[key]; set => inner[key] = value; }
        public ICollection<string> Keys => inner.Keys;
        public ICollection<object?> Values => inner.Values;
        public int Count => inner.Count;
        public bool IsReadOnly => false;
        public void Add(string key, object? value) => inner.Add(key, value);
        public void Add(KeyValuePair<string, object?> item) => inner.Add(item.Key, item.Value);
        public void Clear() => inner.Clear();
        public bool Contains(KeyValuePair<string, object?> item) => inner.Contains(item);
        public bool ContainsKey(string key) => inner.ContainsKey(key);
        public void CopyTo(KeyValuePair<string, object?>[] array, int arrayIndex) => ((ICollection<KeyValuePair<string, object?>>)inner).CopyTo(array, arrayIndex);
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => inner.GetEnumerator();
        public bool Remove(string key) => inner.Remove(key);
        public bool Remove(KeyValuePair<string, object?> item) => inner.Remove(item.Key);
        public bool TryGetValue(string key, out object? value) => inner.TryGetValue(key, out value);
        IEnumerator IEnumerable.GetEnumerator() => inner.GetEnumerator();
    }

    private sealed record DictContainerModel(
        Hashtable Ht,
        IDictionary<string, object?> Rw,
        string TargetHt,
        string TargetRw,
        string TargetNull,
        object? NullParent,
        DateTime DateParent,
        string TargetDate,
        List<object?> DistinctBag,
        List<object?> StrictBag);

    private sealed class DictContainerValidator : Validator<DictContainerModel>
    {
        protected override void Rules(RuleBuilder<DictContainerModel> rules) =>
            rules.Field(x => x.TargetHt, [Rule.Same("ht.k")])
                .Field(x => x.TargetRw, [Rule.Same("rw.k")])
                .Field(x => x.TargetNull, [Rule.Same("null_parent.missing")])
                .Field(x => x.TargetDate, [Rule.Same("date_parent.year")])
                .Field(x => x.DistinctBag, [Rule.Distinct()])
                .Field(x => x.StrictBag, [Rule.Distinct().Strict()]);
    }

    private sealed record ObjectRulesModel(
        object? BoundObj,
        object? InObj,
        object? NotInObj,
        object? InArrObj,
        string? NumStr,
        string? IntStr,
        string? UrlVal,
        object? BoxedStr,
        List<string> Pool,
        object? ForEachObj);

    private sealed class ObjectRulesValidator : Validator<ObjectRulesModel>
    {
        protected override void Rules(RuleBuilder<ObjectRulesModel> rules)
        {
            rules.Field(x => x.BoundObj, [Rule.Min(1), Rule.Between(1, 10)]);
            rules.Field(x => x.InObj, [Rule.In("a", "b")]);
            rules.Field(x => x.NotInObj, [Rule.NotIn("a", "b")]);
            rules.Field(x => x.InArrObj, [Rule.InArray("pool")]);
            rules.Field(x => x.NumStr, [Rule.Numeric()]);
            rules.Field(x => x.IntStr, [Rule.Integer()]);
            rules.Field(x => x.UrlVal, "url:https");
            rules.Field(x => x.BoxedStr, [Rule.String()]);
            rules.Field(x => x.ForEachObj, [Rule.ForEach("exclude_if:in_obj,a|min:1")]);
        }
    }

    private sealed record ExclusionAndPresenceModel(
        string Trigger,
        bool Accepted,
        bool Declined,
        string? ProhibitedTarget,
        string? Prohibitor,
        string? ReqAccepted,
        string? ReqDeclined,
        string? ReqWithout,
        string? ReqWithoutAll,
        string? AbsentRef,
        string ExclIf,
        string ExclUnless,
        string ExclWith,
        string ExclWithout);

    private sealed class ExclusionAndPresenceValidator(Func<bool> outer, Func<bool> inner) : Validator<ExclusionAndPresenceModel>
    {
        protected override void Rules(RuleBuilder<ExclusionAndPresenceModel> rules)
        {
            rules.Field(x => x.Prohibitor, [Rule.Prohibits("prohibited_target")]);
            rules.Field(x => x.ReqAccepted, [Rule.RequiredIfAccepted("accepted")]);
            rules.Field(x => x.ReqDeclined, [Rule.RequiredIfDeclined("declined")]);
            rules.Field(x => x.ReqWithout, [Rule.RequiredWithout("absent_ref")]);
            rules.Field(x => x.ReqWithoutAll, [Rule.RequiredWithoutAll("absent_ref", "prohibited_target")]);
            rules.Field(x => x.ExclIf, [Rule.When(outer, [Rule.When(inner, "exclude_if:trigger,go")]), Rule.Min(5)]);
            rules.Field(x => x.ExclUnless, [Rule.ExcludeUnless("trigger", "stop"), Rule.Min(5)]);
            rules.Field(x => x.ExclWith, [Rule.ExcludeWith("trigger"), Rule.Min(5)]);
            rules.Field(x => x.ExclWithout, [Rule.ExcludeWithout("absent_ref"), Rule.Min(5)]);
            rules.Field(x => x.AbsentRef, [Rule.Sometimes(), Rule.Custom((_, _, _) => { })]);
        }
    }
}

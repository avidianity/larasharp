using System.Buffers.Binary;
using System.Collections;
using FluentValidation;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class RuleFactoryAndStructuredCompilerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void RuleFactoryProducesExpectedNamedAndStructuredDescriptors()
    {
        RuleDescriptor[] all =
        [
            Rule.Bail(), Rule.ExcludeIf("a", 1), Rule.Nullable(), Rule.ExcludeWith("a"),
            Rule.Sometimes(), Rule.ExcludeUnless("a", 1), Rule.Exclude(), Rule.ExcludeWithout("a"),
            Rule.When(true, "required", "nullable"), Rule.When(false, "required"),
            Rule.When(() => true, "required", "nullable"), Rule.When(() => false, "required"),
            Rule.ForEach("string"),
            Rule.Required(), Rule.RequiredIf("a", 1), Rule.RequiredWith("a"), Rule.RequiredIfAccepted("a"),
            Rule.RequiredUnless("a", 1), Rule.RequiredWithAll("a"), Rule.RequiredIfDeclined("a"),
            Rule.RequiredWithout("a"), Rule.Filled(), Rule.RequiredWithoutAll("a"),
            Rule.Present(), Rule.PresentIf("a", 1), Rule.PresentWith("a"), Rule.PresentUnless("a", 1), Rule.PresentWithAll("a"),
            Rule.Missing(), Rule.MissingIf("a", 1), Rule.MissingWith("a"), Rule.MissingUnless("a", 1), Rule.MissingWithAll("a"),
            Rule.Prohibited(), Rule.ProhibitedIf("a", 1), Rule.ProhibitedIfAccepted("a"),
            Rule.ProhibitedUnless("a", 1), Rule.ProhibitedIfDeclined("a"), Rule.Prohibits("a"),
            Rule.Accepted(), Rule.AcceptedIf("a", 1), Rule.Declined(), Rule.DeclinedIf("a", 1),
            Rule.Boolean(), Rule.Boolean(strict: true), Rule.String(), Rule.Array("a"), Rule.Array(null!),
            Rule.Numeric(), Rule.Same("a"), Rule.Integer(), Rule.Different("a"), Rule.List(),
            Rule.Confirmed(), Rule.Confirmed("pass_conf"), Rule.In("a", "b"), Rule.In(null!),
            Rule.InArray("items.*"), Rule.NotIn("x"), Rule.NotIn(null!), Rule.InArrayKeys("a"),
            Rule.RequiredArrayKeys("a"), Rule.Min(1), Rule.Gt("a"), Rule.Max(5), Rule.Gte("a"),
            Rule.Size(3), Rule.Lt("a"), Rule.Between(1, 5), Rule.Lte("a"),
            Rule.Decimal(2), Rule.Decimal(2, 4), Rule.Digits(4), Rule.DigitsBetween(2, 4),
            Rule.MinDigits(2), Rule.MultipleOf(5), Rule.MaxDigits(6),
            Rule.ActiveUrl(), Rule.Ulid(), Rule.StartsWith("a"), Rule.Ip(), Rule.Regex("/^a$/"),
            Rule.Ipv4(), Rule.DoesntStartWith("b"), Rule.Ipv6(), Rule.NotRegex("/^z$/"),
            Rule.MacAddress(), Rule.EndsWith("z"), Rule.HexColor(), Rule.Encoding("utf-8"),
            Rule.Json(), Rule.DoesntEndWith("x"), Rule.Timezone(),
            Rule.Alpha(), Rule.Alpha(ascii: true), Rule.Ascii(),
            Rule.AlphaNum(), Rule.AlphaNum(ascii: true), Rule.Lowercase(),
            Rule.AlphaDash(), Rule.AlphaDash(ascii: true), Rule.Uppercase(),
            Rule.Contains("a"), Rule.Contains(null!), Rule.DoesntContain("b"), Rule.DoesntContain(null!),
            Rule.DateFormat("yyyy-MM-dd"), Rule.DateEquals("2026-01-01"),
            Rule.After("2026-01-01"), Rule.AfterOrEqual("2026-01-01"),
            Rule.Before("2026-12-31"), Rule.BeforeOrEqual("2026-12-31"),
            Rule.Dimensions(), Rule.CurrentPassword(), Rule.CurrentPassword("admin"),
        ];

        Assert.All(all, d => Assert.False(string.IsNullOrWhiteSpace(d.Name)));
        Assert.Throws<ArgumentNullException>(() => Rule.When(true, null!));
        Assert.Throws<ArgumentNullException>(() => Rule.When(() => true, null!));
        Assert.Throws<ArgumentNullException>(() => Rule.ForEach(null!));
    }

    [Fact]
    public void RuleSpecConversionsAndEnumerationHandleAllInputs()
    {
        var custom = new DummyCustomRule();
        var plain = new PlainRule("required");

        var fromPlain = RuleSpec.FromRule(plain);
        var fromDesc = RuleSpec.FromRule(Rule.String());
        var fromCustom = RuleSpec.FromCustomRule(custom);
        RuleSpec fromSpecs = new RuleSpec[] { "required", null!, Rule.String() };
        RuleSpec fromStrings = new[] { "required|string", null!, "min:2" };
        RuleSpec fromDescriptors = new RuleDescriptor[] { Rule.Required(), null!, Rule.String() };
        RuleSpec fromIRules = new IRule[] { plain, Rule.String(), null! };

        Assert.Single(fromPlain.Rules);
        Assert.Single(fromDesc.Rules);
        Assert.Single(fromCustom.Rules);
        Assert.Equal(2, fromSpecs.Rules.Count);
        Assert.Equal(3, fromStrings.Rules.Count);
        Assert.Equal(2, fromDescriptors.Rules.Count);
        Assert.Equal(2, fromIRules.Rules.Count);

        var genericCount = 0;
        foreach (var item in fromStrings)
        {
            Assert.Single(item.Rules);
            genericCount++;
        }

        Assert.Equal(3, genericCount);

        var nonGenericCount = 0;
        var enumerator = ((IEnumerable)fromDescriptors).GetEnumerator();
        while (enumerator.MoveNext())
        {
            nonGenericCount++;
        }

        Assert.Equal(2, nonGenericCount);
    }

    [Fact]
    public void DimensionsRuleStoresConstraintsAndRejectsInvalidValues()
    {
        var empty = new DimensionsRule();
        Assert.Null(empty.ExactWidth);
        Assert.Null(empty.ExactHeight);
        Assert.Null(empty.MinimumWidth);
        Assert.Null(empty.MaximumWidth);
        Assert.Null(empty.MinimumHeight);
        Assert.Null(empty.MaximumHeight);
        Assert.Null(empty.AspectRatio);

        var configured = Rule.Dimensions()
            .Width(200).Height(100)
            .MinWidth(100).MaxWidth(400)
            .MinHeight(50).MaxHeight(200)
            .Ratio(2.0);
        Assert.Equal(200, configured.ExactWidth);
        Assert.Equal(100, configured.ExactHeight);
        Assert.Equal(100, configured.MinimumWidth);
        Assert.Equal(400, configured.MaximumWidth);
        Assert.Equal(50, configured.MinimumHeight);
        Assert.Equal(200, configured.MaximumHeight);
        Assert.Equal(2.0, configured.AspectRatio);

        Assert.Throws<ArgumentOutOfRangeException>(() => Rule.Dimensions().Width(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rule.Dimensions().Ratio(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rule.Dimensions().Ratio(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rule.Dimensions().Ratio(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rule.Dimensions().Ratio(double.PositiveInfinity));
    }

    [Fact]
    public async Task StructuredCompilerCompilesDimensionsFilesDatesPasswordsAndDistinct()
    {
        var png = MakePng(200, 100);
        var payload = new StructuredPayload(
            Photo: png,
            TypedByMime: png,
            DateText: "2026-06-15",
            NativeDate: new DateOnly(2026, 6, 15),
            BoxedDate: "2026-06-15",
            Secret: "Str0ng!Pass",
            Tags: ["a", "b"]);

        IValidator<StructuredPayload> validator = new StructuredPayloadValidator();
        var ok = await validator.ValidateAsync(payload, Token).ConfigureAwait(true);
        Assert.True(ok.IsValid);

        var bad = await validator.ValidateAsync(
            payload with { DateText = "2019-01-01", BoxedDate = "not-a-date", Tags = ["a", "a"] },
            Token).ConfigureAwait(true);
        Assert.False(bad.IsValid);

        Assert.Throws<InvalidOperationException>(() => ((IValidator<BadFileTarget>)new BadFileTargetValidator()).Validate(new BadFileTarget("x")));
        Assert.Throws<InvalidOperationException>(() => ((IValidator<BadDateTarget>)new BadDateTargetValidator()).Validate(new BadDateTarget(1)));
    }

    [Fact]
    public async Task RuleOptionParserParsesAndValidatesEmailDimensionsAndDatabaseOptions()
    {
        var png = MakePng(150, 100);
        var okDims = await DynamicValidator.Make(
            new Dictionary<string, object?>
            {
                ["img"] = png,
                ["img2"] = png,
                ["mail"] = "user@example.com",
            },
            new Dictionary<string, RuleSpec>
            {
                ["img"] = "dimensions:width=150,height=100,min_width=100,max_width=200,min_height=50,max_height=150,ratio=3/2",
                ["img2"] = "dimensions:ratio=1.5",
                ["mail"] = "email:,rfc,strict,filter,filter_unicode,spoof",
            }).CheckAsync(Token).ConfigureAwait(true);
        Assert.False(okDims.Fails);

        string[] badDimRules =
        [
            "dimensions",
            "dimensions:bad",
            "dimensions:=10",
            "dimensions:width=",
            "dimensions:unknown=10",
            "dimensions:width=0",
            "dimensions:width=abc",
            "dimensions:ratio=1/0",
            "dimensions:ratio=abc",
            "dimensions:ratio=-1",
        ];
        foreach (var rule in badDimRules)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => DynamicValidator.Make(
                new Dictionary<string, object?> { ["img"] = png },
                new Dictionary<string, RuleSpec> { ["img"] = rule }).CheckAsync(Token)).ConfigureAwait(true);
        }

        await Assert.ThrowsAsync<ArgumentException>(() => DynamicValidator.Make(
            new Dictionary<string, object?> { ["mail"] = "a@b.com" },
            new Dictionary<string, RuleSpec> { ["mail"] = "email:bogus" }).CheckAsync(Token)).ConfigureAwait(true);

        await Assert.ThrowsAsync<ArgumentException>(() => DynamicValidator.Make(
            new Dictionary<string, object?> { ["*"] = "val" },
            new Dictionary<string, RuleSpec> { ["*"] = "exists:users" }).CheckAsync(Token)).ConfigureAwait(true);

        await Assert.ThrowsAsync<ArgumentException>(() => DynamicValidator.Make(
            new Dictionary<string, object?> { ["email"] = "a@b.com" },
            new Dictionary<string, RuleSpec> { ["email"] = "exists:users,email,only_col" }).CheckAsync(Token)).ConfigureAwait(true);
    }

    internal static FormFile MakePng(int width, int height, int size = 1024)
    {
        var bytes = new byte[size];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(bytes, 0);
        bytes[12] = (byte)'I';
        bytes[13] = (byte)'H';
        bytes[14] = (byte)'D';
        bytes[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "photo", "photo.png")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png",
        };
    }

    private sealed class PlainRule(string name) : IRule
    {
        public string Name => name;
    }

    private sealed class DummyCustomRule : ICustomRule
    {
        public ValueTask ValidateAsync(string attribute, object? value, Action<string> fail, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed record StructuredPayload(
        IFormFile? Photo,
        IFormFile? TypedByMime,
        string? DateText,
        DateOnly NativeDate,
        object? BoxedDate,
        string? Secret,
        IReadOnlyList<string> Tags);

    private sealed record BadFileTarget(string Text);

    private sealed record BadDateTarget(int Number);

    private sealed class StructuredPayloadValidator : Validator<StructuredPayload>
    {
        protected override void Rules(RuleBuilder<StructuredPayload> rules) =>
            rules.Field(x => x.Photo, [
                    Rule.Image()
                        .Min(1).Max(10).Size(1)
                        .Extensions("png")
                        .Types("png")
                        .Dimensions(d => d.Width(200).Height(100).MinWidth(100).MaxWidth(400).MinHeight(50).MaxHeight(200).Ratio(2.0)),
                    Rule.Dimensions().Width(200).Height(100).MinWidth(100).MaxWidth(400).MinHeight(50).MaxHeight(200).Ratio(2.0),
                ])
                .Field(x => x.TypedByMime, [Rule.File().Types("image/png").Encoding("latin1")])
                .Field(x => x.DateText, [Rule.Date().Format("yyyy-MM-dd").After("2020-01-01")])
                .Field(x => x.NativeDate, [Rule.Date()])
                .Field(x => x.BoxedDate, [Rule.Date()])
                .Field(x => x.Secret, [Rule.Password().Min(8).Letters().MixedCase().Numbers().Symbols()])
                .Field(x => x.Tags, [Rule.Distinct()]);
    }

    private sealed class BadFileTargetValidator : Validator<BadFileTarget>
    {
        protected override void Rules(RuleBuilder<BadFileTarget> rules) =>
            rules.Field(x => x.Text, [Rule.File()]);
    }

    private sealed class BadDateTargetValidator : Validator<BadDateTarget>
    {
        protected override void Rules(RuleBuilder<BadDateTarget> rules) =>
            rules.Field(x => x.Number, [Rule.Date()]);
    }
}

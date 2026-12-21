using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Support;
using System.Collections.ObjectModel;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class ExtendedValidationRulesTests
{
    public ExtendedValidationRulesTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public void DateRulesValidateStringsFormatsRangesAndClockRelatives()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        var validator = new InlineValidator<DatePayload>();
        validator.RuleFor(x => x.RawDate).ValidDate().DateFormat("yyyy-MM-dd", "dd/MM/yyyy");
        validator.RuleFor(x => x.Start).Date(d => d.AfterOrEqualToday(clock).Before(new DateOnly(2027, 1, 1)));
        validator.RuleFor(x => x.End).Date(d => d.After(x => x.Start).BeforeOrEqual(new DateOnly(2027, 12, 31)));
        validator.RuleFor(x => x.Exact).Date(d => d.Today(clock).EqualTo(new DateOnly(2026, 6, 15)));
        validator.RuleFor(x => x.Historical).Date(d => d.BeforeToday(clock).Between(new DateOnly(2020, 1, 1), new DateOnly(2026, 6, 14)));
        validator.RuleFor(x => x.PublishedAt).Date(d => d.Future(clock));
        validator.RuleFor(x => x.CreatedAt).Date(d => d.Past(clock));

        var ok = new DatePayload(
            "2026-06-15",
            new DateOnly(2026, 6, 15),
            new DateOnly(2026, 6, 20),
            new DateOnly(2026, 6, 15),
            new DateOnly(2025, 1, 1),
            new DateTimeOffset(2026, 6, 15, 13, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 6, 15, 11, 0, 0, TimeSpan.Zero));
        Assert.True(validator.Validate(ok).IsValid);

        var bad = new DatePayload(
            "not-a-date",
            new DateOnly(2026, 6, 14),
            new DateOnly(2026, 6, 10),
            new DateOnly(2026, 6, 16),
            new DateOnly(2026, 6, 15),
            new DateTimeOffset(2026, 6, 15, 11, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 6, 15, 13, 0, 0, TimeSpan.Zero));
        var failed = validator.Validate(bad);
        AssertErrors(failed, [
            "The raw date field must be a valid date.",
            "The raw date field must match the format yyyy-MM-dd, dd/MM/yyyy.",
            "The start field must be a date after or equal to today.",
            "The end field must be a date after 2026-06-14.",
            "The exact field must be a date equal to today.",
            "The historical field must be a date before today.",
            "The published at field must be a date after now.",
            "The created at field must be a date before now.",
        ]);

        var extra = new InlineValidator<ExtraDatePayload>();
        extra.RuleFor(x => x.AfterToday).Date(d => d.AfterToday(clock));
        extra.RuleFor(x => x.OnOrBeforeToday).Date(d => d.BeforeOrEqualToday(clock));
        extra.RuleFor(x => x.Timestamp).Date(d => d.Past(clock));
        Assert.True(extra.Validate(new ExtraDatePayload(new DateOnly(2026, 6, 16), new DateOnly(2026, 6, 15), new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc))).IsValid);
        Assert.False(extra.Validate(new ExtraDatePayload(new DateOnly(2026, 6, 15), new DateOnly(2026, 6, 16), new DateTime(2026, 6, 15, 14, 0, 0, DateTimeKind.Utc))).IsValid);
    }

    [Fact]
    public void NumericAndDigitRulesValidateMultiplesDecimalsDigitsAndStrings()
    {
        var validator = new InlineValidator<NumericPayload>();
        validator.RuleFor(x => x.Step).MultipleOf(5);
        validator.RuleFor(x => x.Price).DecimalPlaces(2);
        validator.RuleFor(x => x.RateText).DecimalPlaces(1, 3);
        validator.RuleFor(x => x.Pin).Digits(4);
        validator.RuleFor(x => x.Code).DigitsBetween(3, 5);
        validator.RuleFor(x => x.MinNum).MinDigits(3);
        validator.RuleFor(x => x.MaxNum).MaxDigits(4);
        validator.RuleFor(x => x.NumStr).Numeric();
        validator.RuleFor(x => x.IntStr).WholeNumber();

        Assert.True(validator.Validate(new NumericPayload(15, 12.50m, "1.25", 1234, "1234", 100L, 9999, "-42.5", "-99")).IsValid);

        var failed = validator.Validate(new NumericPayload(7, 12.5m, "1.2345", 123, "12", 9L, 10000, "abc", "12.3"));
        AssertErrors(failed, [
            "The step field must be a multiple of 5.",
            "The price field must have 2 decimal places.",
            "The rate text field must have between 1 and 3 decimal places.",
            "The pin field must be 4 digits.",
            "The code field must be between 3 and 5 digits.",
            "The min num field must have at least 3 digits.",
            "The max num field must not have more than 4 digits.",
            "The num str field must be a number.",
            "The int str field must be an integer.",
        ]);

        Assert.Throws<ArgumentOutOfRangeException>(() => validator.RuleFor(x => x.Step).MultipleOf(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => validator.RuleFor(x => x.Price).DecimalPlaces(3, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => validator.RuleFor(x => x.Pin).Digits(0));
    }

    [Fact]
    public async Task ExtendedFormatRulesValidateSchemesVersionsColorsMacJsonTimezoneAffixesAndActiveUrl()
    {
        var validator = new InlineValidator<ExtendedFormatPayload>();
        validator.RuleFor(x => x.FtpUrl).Url("ftp", "sftp");
        validator.RuleFor(x => x.LiveUrl).ActiveUrlAsync((host, _) => Task.FromResult(host == "active.test"));
        validator.RuleFor(x => x.UuidV4).Uuid(4);
        validator.RuleFor(x => x.AsciiAlpha).Alpha(asciiOnly: true);
        validator.RuleFor(x => x.AsciiAlphaNum).AlphaNumeric(asciiOnly: true);
        validator.RuleFor(x => x.AsciiDash).AlphaDash(asciiOnly: true);
        validator.RuleFor(x => x.AsciiOnly).Ascii();
        validator.RuleFor(x => x.Color).HexColor();
        validator.RuleFor(x => x.Mac).MacAddress();
        validator.RuleFor(x => x.JsonText).Json();
        validator.RuleFor(x => x.Zone).Timezone();
        validator.RuleFor(x => x.Prefixed).StartsWith("pre_", "alt_").DoesntStartWith("bad_");
        validator.RuleFor(x => x.Suffixed).EndsWith(".json", ".toon").DoesntEndWith(".exe");
        validator.RuleFor(x => x.NoDigits).NotMatches(@"\d+");

        var ct = TestContext.Current.CancellationToken;
        var valid = new ExtendedFormatPayload(
            "sftp://files.test/a",
            "https://active.test/ping",
            "550e8400-e29b-41d4-a716-446655440000",
            "Hello",
            "Hello123",
            "hello_1-2",
            "ASCII-123!",
            "#ff00aa88",
            "AA:BB:CC:DD:EE:FF",
            """{"ok":true}""",
            "UTC",
            "pre_value",
            "payload.toon",
            "letters");
        Assert.True((await validator.ValidateAsync(valid, ct)).IsValid);

        var bad = new ExtendedFormatPayload(
            "https://files.test/a",
            "https://dead.test/ping",
            "0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10",
            "Café",
            "Café1",
            "café-1",
            "café",
            "#12345",
            "AA:BB-CC:DD:EE:FF",
            "{broken",
            "Mars/Olympus",
            "bad_item",
            "virus.exe",
            "abc123");
        var failed = await validator.ValidateAsync(bad, ct);
        var fields = failed.Errors.Select(e => e.PropertyName).ToHashSet(StringComparer.Ordinal);
        Assert.All(["ftp_url", "live_url", "uuid_v4", "ascii_alpha", "ascii_alpha_num", "ascii_dash"], f => Assert.Contains(f, fields));
        AssertErrors(failed, [
            "The ascii only field must only contain single-byte alphanumeric characters and symbols.",
            "The color field must be a valid hexadecimal color.",
            "The mac field must be a valid MAC address.",
            "The json text field must be a valid JSON string.",
            "The zone field must be a valid timezone.",
            "The prefixed field must start with one of the following: pre_, alt_.",
            "The prefixed field must not start with one of the following: bad_.",
            "The suffixed field must end with one of the following: .json, .toon.",
            "The suffixed field must not end with one of the following: .exe.",
            "The no digits field format is invalid.",
        ]);

        var dnsValidator = new InlineValidator<ActiveUrlSample>();
        dnsValidator.RuleFor(x => x.Url).ActiveUrlAsync();
        Assert.False((await dnsValidator.ValidateAsync(new ActiveUrlSample("not-a-url"), ct)).IsValid);
        Assert.False((await dnsValidator.ValidateAsync(new ActiveUrlSample("https://nonexistent.invalid"), ct)).IsValid);
        Assert.Throws<ArgumentOutOfRangeException>(() => validator.RuleFor(x => x.UuidV4).Uuid(9));
    }

    [Fact]
    public void AcceptanceComparisonPresenceProhibitionAndCollectionRulesValidateInputs()
    {
        var validator = new BehaviorValidator();

        var ok = new BehaviorPayload(
            "yes", "no", "1", true, "ABC", "ABC", "XYZ", "core", ["core", "api"],
            RequireConsent: true, "on", 0, "A", null, null, null,
            ["core", "api"],
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["env"] = "prod", ["owner"] = "team" }));
        Assert.True(validator.Validate(ok).IsValid);

        var bad = new BehaviorPayload(
            "no", "yes", "maybe", "true", "ABC", "DIFF", "ABC", "missing", ["core"],
            RequireConsent: true, "no", "yes", "A", "B", "forbidden", "also",
            ["core", "legacy"],
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["other"] = "1" }));
        var failed = validator.Validate(bad);
        AssertErrors(failed, [
            "The terms field must be accepted.",
            "The marketing opt out field must be declined.",
            "The flag field must be true or false.",
            "The strict flag field must be true or false.",
            "The repeat code field must match code.",
            "The backup code field and code must be different.",
            "The primary tag field must exist in the allowed values.",
            "The exclusive a field prohibits other fields from being present.",
            "The blocked when flag field is prohibited.",
            "The tags field is missing a required value.",
            "The tags field must not contain any of the prohibited values.",
            "The metadata field must contain at least one of the following keys: env, region.",
            "The metadata field must contain entries for: env, owner.",
        ]);
    }

    [Fact]
    public void PresenceRulesHandleFilledPresentMissingAndConditionalRequired()
    {
        var validator = new PresenceValidator();

        var ok = new PresencePayload(
            Nickname: PatchFields.Unset<string?>(),
            PatchPresent: PatchFields.Set<string?>(null),
            PatchMissing: PatchFields.Unset<string?>(),
            Flag: true, A: "a", B: "b",
            PresentCond: PatchFields.Set<string?>(""),
            MissingCond: PatchFields.Unset<string?>(),
            ReqIf: "filled",
            ReqWith: "filled",
            ReqWithout: null,
            Consent: true, Decline: false, ReqConsent: "reason");
        Assert.True(validator.Validate(ok).IsValid);

        var bad = new PresencePayload(
            Nickname: PatchFields.Set<string?>("   "),
            PatchPresent: PatchFields.Unset<string?>(),
            PatchMissing: PatchFields.Set<string?>(null),
            Flag: true, A: null, B: null,
            PresentCond: PatchFields.Unset<string?>(),
            MissingCond: PatchFields.Set<string?>("x"),
            ReqIf: "",
            ReqWith: null,
            ReqWithout: "",
            Consent: "yes", Decline: "no", ReqConsent: null);
        var failed = validator.Validate(bad);
        AssertErrors(failed, [
            "The nickname field must have a value.",
            "The patch present field must be present.",
            "The patch missing field must be missing.",
            "The present cond field must be present.",
            "The missing cond field must be missing.",
            "The req if field is required.",
            "The req without field is required.",
            "The req consent field is required.",
        ]);
    }

    private static void AssertErrors(FluentValidation.Results.ValidationResult result, string[] expected)
    {
        var messages = result.Errors.Select(e => e.ErrorMessage).ToHashSet(StringComparer.Ordinal);
        Assert.All(expected, item => Assert.Contains(item, messages));
    }

    private sealed record DatePayload(
        string? RawDate,
        DateOnly Start,
        DateOnly? End,
        DateOnly? Exact,
        DateOnly? Historical,
        DateTimeOffset? PublishedAt,
        DateTimeOffset? CreatedAt);

    private sealed record ExtraDatePayload(DateOnly AfterToday, DateOnly OnOrBeforeToday, DateTime Timestamp);

    private sealed record NumericPayload(
        int Step,
        decimal Price,
        string? RateText,
        int Pin,
        string? Code,
        long MinNum,
        int MaxNum,
        string? NumStr,
        string? IntStr);

    private sealed record ExtendedFormatPayload(
        string? FtpUrl,
        string? LiveUrl,
        string? UuidV4,
        string? AsciiAlpha,
        string? AsciiAlphaNum,
        string? AsciiDash,
        string? AsciiOnly,
        string? Color,
        string? Mac,
        string? JsonText,
        string? Zone,
        string? Prefixed,
        string? Suffixed,
        string? NoDigits);

    private sealed record ActiveUrlSample(string? Url);

    private sealed record BehaviorPayload(
        object? Terms,
        object? MarketingOptOut,
        object? Flag,
        object? StrictFlag,
        string? Code,
        string? RepeatCode,
        string? BackupCode,
        string? PrimaryTag,
        string[]? AllowedTags,
        bool RequireConsent,
        object? ConditionalAccept,
        object? ConditionalDecline,
        string? ExclusiveA,
        string? ExclusiveB,
        string? BlockedWhenFlag,
        string? BlockedUnlessFlag,
        string[]? Tags,
        IReadOnlyDictionary<string, string>? Metadata);

    private sealed record PresencePayload(
        PatchField<string?> Nickname,
        PatchField<string?> PatchPresent,
        PatchField<string?> PatchMissing,
        bool Flag,
        string? A,
        string? B,
        PatchField<string?> PresentCond,
        PatchField<string?> MissingCond,
        string? ReqIf,
        string? ReqWith,
        string? ReqWithout,
        object? Consent,
        object? Decline,
        string? ReqConsent);

    private sealed class BehaviorValidator : AbstractValidator<BehaviorPayload>
    {
        public BehaviorValidator()
        {
            RuleFor(x => x.Terms).Accepted();
            RuleFor(x => x.MarketingOptOut).Declined();
            RuleFor(x => x.Flag).BooleanValue();
            RuleFor(x => x.StrictFlag).BooleanValue(strict: true);
            RuleFor(x => x.RepeatCode).Same(x => x.Code);
            RuleFor(x => x.BackupCode).Different(x => x.Code);
            RuleFor(x => x.PrimaryTag).InCollection(x => x.AllowedTags);
            RuleFor(x => x.ConditionalAccept).AcceptedIf(x => x.RequireConsent);
            RuleFor(x => x.ConditionalDecline).DeclinedIf(x => x.RequireConsent);
            RuleFor(x => x.ExclusiveA).Prohibits(x => x.ExclusiveB);
            RuleFor(x => x.BlockedWhenFlag).ProhibitedIf(x => x.RequireConsent).ProhibitedIfAccepted(x => x.Terms);
            RuleFor(x => x.BlockedUnlessFlag).ProhibitedUnless(x => x.RequireConsent).ProhibitedIfDeclined(x => x.MarketingOptOut);
            RuleFor(x => x.Tags).Contains("core", "api").DoesntContain("legacy");
            RuleFor(x => x.Metadata).HasAnyKey("env", "region").HasAllKeys("env", "owner");
        }
    }

    private sealed class PresenceValidator : AbstractValidator<PresencePayload>
    {
        public PresenceValidator()
        {
            RuleFor(x => x.Nickname).Filled();
            RuleFor(x => x.PatchPresent).Present();
            RuleFor(x => x.PatchMissing).Missing();
            RuleFor(x => x.PresentCond).PresentIf(x => x.Flag).PresentUnless(x => !x.Flag).PresentWith(x => x.A).PresentWithAll(x => x.A, x => x.B);
            RuleFor(x => x.MissingCond).MissingIf(x => x.Flag).MissingUnless(x => !x.Flag).MissingWith(x => x.A).MissingWithAll(x => x.A, x => x.B);
            RuleFor(x => x.ReqIf).RequiredIf(x => x.Flag).RequiredUnless(x => !x.Flag);
            RuleFor(x => x.ReqWith).RequiredWith(x => x.A).RequiredWithAll(x => x.A, x => x.B);
            RuleFor(x => x.ReqWithout).RequiredWithout(x => x.A).RequiredWithoutAll(x => x.A, x => x.B);
            RuleFor(x => x.ReqConsent).RequiredIfAccepted(x => x.Consent).RequiredIfDeclined(x => x.Decline);
        }
    }
}

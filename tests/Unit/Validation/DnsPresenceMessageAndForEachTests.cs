using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class DnsPresenceMessageAndForEachTests
{
    public DnsPresenceMessageAndForEachTests() =>
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SystemDnsRecordCheckerRejectsInvalidDomainsAndUnresolvableHosts()
    {
        var checker = new SystemDnsRecordChecker();
        string?[] invalidDomains =
        [
            null,
            "",
            "   ",
            "localhost",
            "127.0.0.1",
            "::1",
            "singlelabel",
            ".leading.com",
            "trailing.com.",
            "double..dot.com",
            "-leading-dash.com",
            "trailing-dash-.com",
            "bad_char!.com",
            new string('a', 64) + ".com",
            string.Join('.', Enumerable.Repeat(new string('a', 60), 5)),
            "\uD800.com",
            "nonexistent-host.invalid",
        ];

        foreach (var domain in invalidDomains)
        {
            Assert.False(await checker.HasValidMailHostAsync(domain!, Token).ConfigureAwait(true));
        }
    }

    [Fact]
    public void PresenceRuleCompilerCoversAllConditionalPresenceAndProhibitionRules()
    {
        IValidator<PresenceModel> validator = new PresenceModelValidator();

        var ok = new PresenceModel(
            Flag: "yes",
            Accepted: true,
            Declined: false,
            PresentVal: "ok",
            MissingVal: null,
            ProhibitedVal: null,
            AcceptVal: "yes",
            DeclineVal: "no",
            StrictBool: true);
        Assert.True(validator.Validate(ok).IsValid);

        var bad = new PresenceModel(
            Flag: "yes",
            Accepted: true,
            Declined: false,
            PresentVal: null,
            MissingVal: "should-be-missing",
            ProhibitedVal: "should-be-prohibited",
            AcceptVal: "no",
            DeclineVal: "yes",
            StrictBool: "true");
        var result = validator.Validate(bad);
        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task RuleMessageFormatterSubstitutesAllStandardPlaceholders()
    {
        var messages = new Dictionary<string, string>
        {
            ["min_f.min"] = ":attribute min :min",
            ["max_f.max"] = ":attribute max :max",
            ["size_f.size"] = ":attribute size :size",
            ["digits_f.digits"] = ":attribute digits :digits val :value",
            ["between_f.between"] = ":attribute between :min and :max",
            ["dec1_f.decimal"] = ":attribute dec :min",
            ["dec2_f.decimal"] = ":attribute dec :min to :max",
            ["fmt_f.date_format"] = ":attribute fmt :format",
            ["after_f.after"] = ":attribute after :date",
            ["before_f.before"] = ":attribute before :date",
            ["eq_f.date_equals"] = ":attribute eq :date",
            ["req_if.required_if"] = ":attribute needs :other in :values (:value)",
        };
        var attributes = new Dictionary<string, string>
        {
            ["trigger"] = "Trigger Field",
            ["after_f"] = "Start Date",
        };
        var data = new Dictionary<string, object?>
        {
            ["trigger"] = "go",
            ["min_f"] = "a",
            ["max_f"] = "abcdef",
            ["size_f"] = "ab",
            ["digits_f"] = "12",
            ["between_f"] = "a",
            ["dec1_f"] = "1.234",
            ["dec2_f"] = "1.2",
            ["fmt_f"] = "not-a-date",
            ["after_f"] = "2020-01-01",
            ["before_f"] = "2030-01-01",
            ["eq_f"] = "2020-01-02",
            ["req_if"] = "",
        };
        var rules = new Dictionary<string, RuleSpec>
        {
            ["min_f"] = "min:3",
            ["max_f"] = "max:3",
            ["size_f"] = "size:4",
            ["digits_f"] = "digits:4",
            ["between_f"] = "between:3,5",
            ["dec1_f"] = "decimal:2",
            ["dec2_f"] = "decimal:2,3",
            ["fmt_f"] = "date_format:yyyy-MM-dd",
            ["after_f"] = "after:2025-01-01",
            ["before_f"] = "before:2025-01-01",
            ["eq_f"] = "date_equals:2025-01-01",
            ["req_if"] = "required_if:trigger,go,run",
        };

        var res = await DynamicValidator.Make(data, rules, messages, attributes).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(res.Fails);
        Assert.Equal("min f min 3", res.Errors["min_f"][0]);
        Assert.Equal("max f max 3", res.Errors["max_f"][0]);
        Assert.Equal("size f size 4", res.Errors["size_f"][0]);
        Assert.Equal("digits f digits 4 val 4", res.Errors["digits_f"][0]);
        Assert.Equal("between f between 3 and 5", res.Errors["between_f"][0]);
        Assert.Equal("dec1 f dec 2", res.Errors["dec1_f"][0]);
        Assert.Equal("dec2 f dec 2 to 3", res.Errors["dec2_f"][0]);
        Assert.Equal("fmt f fmt yyyy-MM-dd", res.Errors["fmt_f"][0]);
        Assert.Equal("Start Date after 2025-01-01", res.Errors["after_f"][0]);
        Assert.Equal("before f before 2025-01-01", res.Errors["before_f"][0]);
        Assert.Equal("eq f eq 2025-01-01", res.Errors["eq_f"][0]);
        Assert.Equal("req if needs Trigger Field in go, run (go)", res.Errors["req_if"][0]);

        IValidator<DateMsgModel> dateValidator = new DateMsgModelValidator();
        var dateRes = await dateValidator.ValidateAsync(new DateMsgModel("bad", "2020-01-01"), Token).ConfigureAwait(true);
        Assert.False(dateRes.IsValid);
        Assert.Contains(dateRes.Errors, e => e.ErrorMessage.Contains("yyyy-MM-dd", StringComparison.Ordinal));
        Assert.Contains(dateRes.Errors, e => e.ErrorMessage.Contains("Cutoff Date", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ForEachRuleValidatorHandlesNullNonEnumerableStopOnFirstAndExclude()
    {
        IValidator<ForEachModel> validator = new ForEachModelValidator();

        var nullRes = await validator.ValidateAsync(new ForEachModel(null, null), Token).ConfigureAwait(true);
        Assert.True(nullRes.IsValid);

        var nonArrayRes = await validator.ValidateAsync(new ForEachModel("not-an-array", ["a", "b"]), Token).ConfigureAwait(true);
        Assert.False(nonArrayRes.IsValid);
        Assert.Contains(nonArrayRes.Errors, e => e.ErrorMessage.Contains("must be an array", StringComparison.Ordinal));

        var stopRes = await validator.ValidateAsync(new ForEachModel(new List<string> { "skip", "x", "y" }, ["x", "y"]), Token).ConfigureAwait(true);
        Assert.False(stopRes.IsValid);
        Assert.Single(stopRes.Errors, e => e.PropertyName.StartsWith("items.", StringComparison.Ordinal));
    }

    private sealed record PresenceModel(
        string Flag,
        bool Accepted,
        bool Declined,
        string? PresentVal,
        string? MissingVal,
        string? ProhibitedVal,
        string AcceptVal,
        string DeclineVal,
        object? StrictBool);

    private sealed class PresenceModelValidator : Validator<PresenceModel>
    {
        protected override void Rules(RuleBuilder<PresenceModel> rules)
        {
            rules.Field(x => x.PresentVal, [Rule.PresentIf("flag", "yes"), Rule.PresentUnless("flag", "no"), Rule.PresentWith("flag"), Rule.PresentWithAll("flag", "accept_val")]);
            rules.Field(x => x.MissingVal, [Rule.MissingIf("flag", "yes"), Rule.MissingUnless("flag", "no"), Rule.MissingWith("flag"), Rule.MissingWithAll("flag", "accept_val")]);
            rules.Field(x => x.ProhibitedVal, [Rule.ProhibitedIfAccepted("accepted"), Rule.ProhibitedIfDeclined("declined")]);
            rules.Field(x => x.AcceptVal, [Rule.AcceptedIf("flag", "yes")]);
            rules.Field(x => x.DeclineVal, [Rule.DeclinedIf("flag", "yes")]);
            rules.Field(x => x.StrictBool, [Rule.Boolean(strict: true)]);
        }
    }

    private sealed record DateMsgModel(string Formatted, string Bounded);

    private sealed class DateMsgModelValidator : Validator<DateMsgModel>
    {
        protected override void Rules(RuleBuilder<DateMsgModel> rules) =>
            rules.Field(x => x.Formatted, [Rule.Date().Format("yyyy-MM-dd")])
                .Field(x => x.Bounded, [Rule.Date().After("2025-01-01")]);

        protected override IReadOnlyDictionary<string, string> Messages() => new Dictionary<string, string>
        {
            ["formatted.date_format"] = "Format must be :format",
            ["bounded.after"] = "Must be after :date",
        };

        protected override IReadOnlyDictionary<string, string> Attributes() => new Dictionary<string, string>
        {
            ["2025-01-01"] = "Cutoff Date",
        };
    }

    private sealed record ForEachModel(object? Items, List<string>? Tags);

    private sealed class ForEachModelValidator : Validator<ForEachModel>
    {
        public ForEachModelValidator() => StopOnFirstFailure = true;

        protected override void Rules(RuleBuilder<ForEachModel> rules) =>
            rules.Field(x => x.Items, [Rule.ForEach("min:3")])
                .Field(x => x.Tags, [Rule.ForEach("min:3")]);
    }
}

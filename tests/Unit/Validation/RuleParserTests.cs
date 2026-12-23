using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class RuleParserTests
{
    [Fact]
    public void ParsesPipeDelimitedRulesWithParametersAndColons()
    {
        var parsed = RuleParser.Parse("bail|required|string|email:rfc,dns|max:255|date_format:Y-m-d H:i:s");

        Assert.Equal(6, parsed.Count);
        AssertToken(parsed[0], "bail");
        AssertToken(parsed[3], "email", "rfc", "dns");
        AssertToken(parsed[4], "max", "255");
        AssertToken(parsed[5], "date_format", "Y-m-d H:i:s");
    }

    [Fact]
    public void PreservesPipesAndCommasInsideRegexAndNotRegex()
    {
        var parsed = RuleParser.Parse("required|regex:/^[a-z|0-9]{1,5}$/i|not_regex:#foo|bar,baz#|max:10");

        Assert.Equal(4, parsed.Count);
        AssertToken(parsed[0], "required");
        AssertToken(parsed[1], "regex", "/^[a-z|0-9]{1,5}$/i");
        AssertToken(parsed[2], "not_regex", "#foo|bar,baz#");
        AssertToken(parsed[3], "max", "10");
    }

    private static void AssertToken(ParsedRule token, string expectedName, params string[] expectedParams)
    {
        Assert.Equal(expectedName, token.Name);
        Assert.Equal(expectedParams, token.Parameters);
    }

    [Fact]
    public void HandlesQuotedEscapedEmptyAndMalformedSegments()
    {
        var quoted = RuleParser.Parse("""in:"a,b",c,"d|e"|""");
        Assert.Single(quoted);
        Assert.Equal("in", quoted[0].Name);
        Assert.Equal(["a,b", "c", "d|e"], quoted[0].Parameters);

        Assert.Empty(RuleParser.Parse(null));
        Assert.Empty(RuleParser.Parse("   "));
        Assert.Empty(RuleParser.Parse("|||:foo|"));

        var trimmed = RuleParser.Parse("  REQUIRED || Max : 50 | ");
        Assert.Equal(2, trimmed.Count);
        Assert.Equal("required", trimmed[0].Name);
        Assert.Equal("max", trimmed[1].Name);
        Assert.Equal(["50"], trimmed[1].Parameters);
    }

    [Fact]
    public void RuleSpecAcceptsStringsStructuredRulesAndMixedArrays()
    {
        RuleSpec fromString = "required|email|max:255";
        RuleSpec fromArray = [Rule.Required(), Rule.Email().RfcCompliant(), Rule.Max(255)];
        RuleSpec mixed = ["required", Rule.Max(255)];
        RuleSpec fromStrings = new[] { "required", "string" };
        RuleSpec fromIRules = new IRule[] { Rule.Required(), Rule.Uuid().Version(4) };

        Assert.Equal(3, fromString.Rules.Count);
        Assert.Equal(3, fromArray.Rules.Count);
        Assert.Equal(2, mixed.Rules.Count);
        Assert.Equal(2, fromStrings.Rules.Count);
        Assert.Equal(2, fromIRules.Rules.Count);
        Assert.IsType<EmailRule>(fromArray.Rules[1]);
        Assert.IsType<UuidRule>(fromIRules.Rules[1]);
    }

    [Fact]
    public void FluentRuleBuildersCaptureStructuredConfiguration()
    {
        var email = Rule.Email().RfcCompliant().Strict().ValidateMxRecord().PreventSpoofing().Filter().FilterUnicode();
        Assert.True(email.Rfc && email.StrictMode && email.ValidateMx && email.SpoofCheck && email.FilterMode && email.FilterUnicodeMode);

        var url = Rule.Url().Protocols("https", "wss");
        Assert.Equal(["https", "wss"], url.AllowedProtocols);

        var distinct = Rule.Distinct().Strict().IgnoreCase();
        Assert.True(distinct.StrictMode && distinct.CaseInsensitive);

        var date = Rule.Date().Format("yyyy-MM-dd").AfterToday().Before("2099-01-01");
        Assert.Equal(["yyyy-MM-dd"], date.Formats);
        Assert.Equal(2, date.Constraints.Count);

        var image = Rule.Image().AllowSvgFiles();
        var file = image.Types("image/png").Extensions("png").Between(10, 500).Encoding("utf-8")
            .Dimensions(d => d.MinWidth(100).MaxHeight(800).Ratio(1.5));
        Assert.True(image.AllowSvg);
        Assert.Equal(10 * 1024, file.MinBytes);
        Assert.Equal(500 * 1024, file.MaxBytes);
        Assert.Equal("utf-8", file.RequiredEncoding);
        Assert.Equal(100, file.ImageDimensions?.MinimumWidth);

        var password = Rule.Password().Min(12).Letters().MixedCase().Numbers().Symbols().Uncompromised(2);
        Assert.Equal(12, password.MinLength);
        Assert.Equal(2, password.UncompromisedThreshold);

        var unique = Rule.Unique("users", "email").Ignore(42).Where("tenant_id", 7).WhereNot("role", "guest")
            .WhereNull("archived_at").WhereNotNull("verified_at").WithoutTrashed().Connection("reporting");
        Assert.Equal("users", unique.Table);
        Assert.Equal("email", unique.Column);
        Assert.Equal(42, unique.IgnoredId);
        Assert.Equal("reporting", unique.ConnectionName);
        Assert.Equal(5, unique.Clauses.Count);

        var exists = Rule.Exists("orgs", "id").WithoutTrashed();
        Assert.Equal("exists:orgs,id", exists.ToString());

        var statusRule = Rule.Enum<SampleStatus>().Only(SampleStatus.Active, SampleStatus.Pending).Except(SampleStatus.Pending);
        Assert.True(statusRule.IsAllowed(SampleStatus.Active));
        Assert.False(statusRule.IsAllowed(SampleStatus.Pending));
        Assert.False(statusRule.IsAllowed("Archived"));
    }

    private enum SampleStatus { Active, Pending, Archived }
}

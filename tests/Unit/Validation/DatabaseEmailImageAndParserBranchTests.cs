using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class DatabaseEmailImageAndParserBranchTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DatabaseExistenceValidatorHandlesAllScalarTypesAndClauses()
    {
        var services = new ServiceCollection()
            .AddSingleton<IDatabaseRuleChecker>(new AlwaysTrueDbChecker())
            .BuildServiceProvider();
        await using var providerLifetime = services.ConfigureAwait(true);

        var data = new Dictionary<string, object?>
        {
            ["nil"] = null,
            ["empty"] = "",
            ["ch"] = 'A',
            ["dec"] = 12.34m,
            ["guid"] = Guid.NewGuid(),
            ["dt"] = DateTime.UtcNow,
            ["dto"] = DateTimeOffset.UtcNow,
            ["date"] = new DateOnly(2026, 4, 5),
            ["time"] = new TimeOnly(10, 20),
            ["en"] = DayOfWeek.Monday,
        };
        var rules = new Dictionary<string, RuleSpec>
        {
            ["nil"] = "exists:users,id",
            ["empty"] = "exists:users,id",
            ["ch"] = "exists:users,code",
            ["dec"] = "exists:users,amount",
            ["guid"] = "exists:users,ext_id",
            ["dt"] = "exists:users,created_at",
            ["dto"] = "exists:users,updated_at",
            ["date"] = "exists:users,birth_date",
            ["time"] = "exists:users,alarm_time",
            ["en"] = "exists:users,day",
        };

        var res = await DynamicValidator.Make(data, rules, services: services).CheckAsync(Token).ConfigureAwait(true);
        Assert.False(res.Fails);

        var reqServices = new ServiceCollection();
        new ValidationServiceProvider().Register(reqServices);
        reqServices.AddSingleton<IDatabaseRuleChecker>(new AlwaysTrueDbChecker());
        reqServices.AddRequestValidator<DbClauseModel>(new DbClauseModelValidator());
        var reqProvider = reqServices.BuildServiceProvider();
        await using var reqLifetime = reqProvider.ConfigureAwait(true);

        var runner = reqProvider.GetRequiredService<IRequestValidator>();
        var clauseErrors = await runner.ValidateAsync(new DbClauseModel("ada@example.com", "fresh@example.com"), Token).ConfigureAwait(true);
        Assert.Contains("unique", clauseErrors.Keys);
    }

    [Fact]
    public async Task EmailModeValidatorCoversStrictFilterAndSpoofBranches()
    {
        var data = new Dictionary<string, object?>
        {
            ["empty"] = "",
            ["ws_local"] = "a b@example.com",
            ["ws_domain"] = "a@ex ample.com",
            ["no_dot"] = "a@localhost",
            ["long_label"] = "a@" + new string('a', 64) + ".com",
            ["lead_dash"] = "a@-bad.com",
            ["trail_dash"] = "a@bad-.com",
            ["greek_spoof"] = "a\u03B1@example.com",
            ["cyrillic_spoof"] = "a\u0430@example.com",
            ["bidi1"] = "a\u061C@example.com",
            ["bidi2"] = "a\u200E@example.com",
            ["bidi3"] = "a\u200F@example.com",
            ["latin_upper"] = "User@Example.com",
        };
        var rules = new Dictionary<string, RuleSpec>
        {
            ["empty"] = "email:strict",
            ["ws_local"] = "email:strict",
            ["ws_domain"] = "email:strict",
            ["no_dot"] = "email:filter",
            ["long_label"] = "email:strict",
            ["lead_dash"] = "email:strict",
            ["trail_dash"] = "email:strict",
            ["greek_spoof"] = "email:spoof",
            ["cyrillic_spoof"] = "email:spoof",
            ["bidi1"] = "email:spoof",
            ["bidi2"] = "email:spoof",
            ["bidi3"] = "email:spoof",
            ["latin_upper"] = "email:spoof",
        };

        var res = await DynamicValidator.Make(data, rules).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(res.Fails);
        Assert.DoesNotContain("empty", res.Errors.Keys);
        Assert.DoesNotContain("latin_upper", res.Errors.Keys);
        string[] expectedFailures =
        [
            "ws_local", "ws_domain", "no_dot", "long_label", "lead_dash", "trail_dash",
            "greek_spoof", "cyrillic_spoof", "bidi1", "bidi2", "bidi3",
        ];
        Assert.All(expectedFailures, key => Assert.Contains(key, res.Errors.Keys));
    }

    [Fact]
    public async Task ImageHeaderHandlesJpegMarkersTruncationAndZeroDimensions()
    {
        var richJpeg = MakeJpegWithMarkers(120, 80);
        var badMarkerJpeg = MakeFile("bad.jpg", "image/jpeg", [0xFF, 0xD8, 0x00, 0x00]);
        var truncJpeg = MakeFile("trunc.jpg", "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF]);
        var zeroPng = RuleFactoryAndStructuredCompilerTests.MakePng(0, 10, 32);

        var res = await DynamicValidator.Make(
            new Dictionary<string, object?>
            {
                ["ok_jpg"] = richJpeg,
                ["bad_jpg"] = badMarkerJpeg,
                ["trunc_jpg"] = truncJpeg,
                ["zero_png"] = zeroPng,
            },
            new Dictionary<string, RuleSpec>
            {
                ["ok_jpg"] = "image|dimensions:width=120,height=80",
                ["bad_jpg"] = "image",
                ["trunc_jpg"] = "image",
                ["zero_png"] = "image",
            }).CheckAsync(Token).ConfigureAwait(true);

        Assert.True(res.Fails);
        Assert.DoesNotContain("ok_jpg", res.Errors.Keys);
        Assert.Contains("bad_jpg", res.Errors.Keys);
        Assert.Contains("trunc_jpg", res.Errors.Keys);
        Assert.Contains("zero_png", res.Errors.Keys);
    }

    [Fact]
    public void RuleParserHandlesEscapesQuotesAndWhitespace()
    {
        var parsed = RuleParser.Parse(@"in:""a,b"",""c\""d"",'e''f',g\,h,i\|j | regex:/^a|b$/ | not_regex:/^c,d$/");
        Assert.Equal(3, parsed.Count);
        Assert.Equal("in", parsed[0].Name);
        Assert.Equal(["a,b", "c\"d", "e'f", "g,h", "i|j"], parsed[0].Parameters);
        Assert.Equal("/^a|b$/", parsed[1].Parameters[0]);
        Assert.Equal("/^c,d$/", parsed[2].Parameters[0]);

        var escapedPipe = RuleParser.Parse(@"starts_with:a\|b|required");
        Assert.Equal(2, escapedPipe.Count);
        Assert.Equal("a|b", escapedPipe[0].Parameters[0]);
    }

    private static FormFile MakeJpegWithMarkers(int width, int height)
    {
        var buf = new List<byte> { 0xFF, 0xD8 };
        byte[] skipMarkers = [0xE0, 0xE1, 0xDB, 0xC4, 0xDD, 0xFE];
        foreach (var marker in skipMarkers)
        {
            buf.AddRange([0xFF, marker, 0x00, 0x04, 0x01, 0x02]);
        }

        buf.AddRange([0xFF, 0x01, 0xFF, 0xD0]);
        buf.AddRange([0xFF, 0xC0, 0x00, 0x0B, 0x08]);
        buf.Add((byte)(height >> 8));
        buf.Add((byte)(height & 0xFF));
        buf.Add((byte)(width >> 8));
        buf.Add((byte)(width & 0xFF));
        buf.AddRange([0x01, 0x01, 0x11, 0x00]);
        return MakeFile("rich.jpg", "image/jpeg", [.. buf]);
    }

    private static FormFile MakeFile(string name, string contentType, byte[] bytes) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "file", name)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType,
        };

    private sealed class AlwaysTrueDbChecker : IDatabaseRuleChecker
    {
        public ValueTask<bool> ExistsAsync(DatabaseRuleQuery query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(true);
    }

    private sealed record DbClauseModel(string Existing, string Unique);

    private sealed class DbClauseModelValidator : Validator<DbClauseModel>
    {
        protected override void Rules(RuleBuilder<DbClauseModel> rules)
        {
            var exists = Rule.Exists("users", "email").Where("a", 1).WhereNot("b", 2).Where("c", null).WhereNot("d", null).WhereNull("e").WhereNotNull("f");
            rules.Field(x => x.Existing, [exists]);
            rules.Field(x => x.Unique, [Rule.Unique("users", "email").Ignore(5, "user_id")]);
        }
    }
}

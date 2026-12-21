using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using System.Text.Json.Serialization;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class ValidationRulesTests
{
    public ValidationRulesTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public void BuiltInFluentValidationRulesHaveMessagesAndDoNotThrow()
    {
        var validator = new InlineValidator<BuiltInSample>();
        validator.RuleFor(x => x.Confirm).Equal(x => x.Password);
        validator.RuleFor(x => x.Other).NotEqual("forbidden");
        validator.RuleFor(x => x.MustBeNull).Null();
        validator.RuleFor(x => x.MustBeEmpty).Empty();
        validator.RuleFor(x => x.Amount).PrecisionScale(5, 2, ignoreTrailingZeros: false);
        validator.RuleFor(x => x.Card).CreditCard();
        validator.RuleFor(x => x.Kind).IsEnumName(typeof(SampleKind), caseSensitive: false);

        var invalid = new BuiltInSample("secret", "nope", "forbidden", "present", "filled", 1234.567m, "1234", "bogus");
        var result = validator.Validate(invalid);

        Assert.False(result.IsValid);
        Assert.Equal("The confirm field must be equal to secret.", ErrorFor(result, "confirm"));
        Assert.Equal("The other field must not be equal to forbidden.", ErrorFor(result, "other"));
        Assert.Equal("The must be null field must be empty.", ErrorFor(result, "must_be_null"));
        Assert.Equal("The must be empty field must be empty.", ErrorFor(result, "must_be_empty"));
        Assert.Equal("The amount field must have at most 5 digits and 2 decimal places.", ErrorFor(result, "amount"));
        Assert.Equal("The card field must be a valid credit card number.", ErrorFor(result, "card"));
        Assert.Equal("The selected kind is invalid.", ErrorFor(result, "kind"));
    }

    [Fact]
    public async Task ScopedMessageCatalogOverridesMessagesWithoutRacingOtherHosts()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "larasharp-lang-" + Guid.NewGuid().ToString("N"));
        var langDir = Path.Combine(tempRoot, "lang", "en");
        Directory.CreateDirectory(langDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(langDir, "http-validation.json"),
                """{"NotEmptyValidator":"Custom required for {PropertyName}."}""",
                TestContext.Current.CancellationToken);
            var customCatalog = MessageCatalog.Load(tempRoot);
            ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));

            var validator = new InlineValidator<RenamedPayload>();
            validator.RuleFor(x => x.ApiKey).NotEmpty();
            var services = new ServiceCollection()
                .AddSingleton(customCatalog)
                .AddRequestValidator(validator)
                .AddScoped<Larasharp.Framework.Validation.Contracts.IRequestValidator, RequestValidator>()
                .BuildServiceProvider();
            await using var lifetime = services.ConfigureAwait(false);

            var requestValidator = services.GetRequiredService<Larasharp.Framework.Validation.Contracts.IRequestValidator>();
            var errors = await requestValidator.ValidateAsync(
                new RenamedPayload("", new PatchField<string>("ok")),
                TestContext.Current.CancellationToken);

            Assert.Equal(["Custom required for x-api-key."], errors["x-api-key"]);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CollectionRulesEnforceMinExactBetweenAndUnique()
    {
        Assert.Throws<ArgumentNullException>("rule", () => CollectionRules.MinItems<CollectionSample, string[]?>(null!, 1));
        Assert.Throws<ArgumentNullException>("rule", () => CollectionRules.ExactItems<CollectionSample, string[]?>(null!, 1));
        Assert.Throws<ArgumentNullException>("rule", () => CollectionRules.ItemsBetween<CollectionSample, string[]?>(null!, 1, 2));
        Assert.Throws<ArgumentNullException>("rule", () => CollectionRules.UniqueItems<CollectionSample, string[]?>(null!));

        var bad = new InlineValidator<CollectionSample>();
        Assert.Throws<ArgumentOutOfRangeException>(() => bad.RuleFor(x => x.Min).MinItems(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => bad.RuleFor(x => x.Exact).ExactItems(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => bad.RuleFor(x => x.Between).ItemsBetween(-1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => bad.RuleFor(x => x.Between).ItemsBetween(3, 2));

        var validator = new InlineValidator<CollectionSample>();
        validator.RuleFor(x => x.Min).MinItems(2);
        validator.RuleFor(x => x.Exact).ExactItems(2);
        validator.RuleFor(x => x.Between).ItemsBetween(1, 3);
        validator.RuleFor(x => x.Unique).UniqueItems();
        validator.RuleFor(x => x.CaseUnique).UniqueItems(StringComparer.OrdinalIgnoreCase);

        Assert.True(validator.Validate(new CollectionSample(null, null, null, null, null)).IsValid);
        Assert.True(validator.Validate(new CollectionSample(["a", "b"], ["a", "b"], ["a"], ["a", "b"], ["a", "B"])).IsValid);
        Assert.True(validator.Validate(new CollectionSample(["a", "b", "c"], ["a", "b"], ["a", "b", "c"], [], [])).IsValid);

        var failed = validator.Validate(new CollectionSample(["a"], ["a", "b", "c"], [], ["a", "a"], ["a", "A"]));
        Assert.Equal("The min field must have at least 2 items.", ErrorFor(failed, "min"));
        Assert.Equal("The exact field must contain 2 items.", ErrorFor(failed, "exact"));
        Assert.Equal("The between field must have between 1 and 3 items.", ErrorFor(failed, "between"));
        Assert.Equal("The unique field has a duplicate value.", ErrorFor(failed, "unique"));
        Assert.Equal("The case unique field has a duplicate value.", ErrorFor(failed, "case_unique"));

        var tooFewExact = validator.Validate(new CollectionSample(["a", "b"], ["a"], ["a", "b", "c", "d"], ["a"], ["a"]));
        Assert.Equal("The exact field must contain 2 items.", ErrorFor(tooFewExact, "exact"));
        Assert.Equal("The between field must have between 1 and 3 items.", ErrorFor(tooFewExact, "between"));

        var streamValidator = new InlineValidator<StreamSample>();
        streamValidator.RuleFor(x => x.Items).MinItems(2);
        streamValidator.RuleFor(x => x.ZeroMin).MinItems(0);
        Assert.True(streamValidator.Validate(new StreamSample(YieldTwo(), [])).IsValid);
        Assert.False(streamValidator.Validate(new StreamSample(YieldOne(), [])).IsValid);
    }

    private static IEnumerable<string> YieldOne()
    {
        yield return "a";
    }

    private static IEnumerable<string> YieldTwo()
    {
        yield return "a";
        yield return "b";
    }

    [Fact]
    public void FormatRulesValidateUrlsUuidsUlidsIpsAndCharacters()
    {
        var validator = new InlineValidator<FormatSample>();
        validator.RuleFor(x => x.Web).Url();
        validator.RuleFor(x => x.SecureWeb).Url(requireHttps: true);
        validator.RuleFor(x => x.Id).Uuid();
        validator.RuleFor(x => x.UlidValue).Ulid();
        validator.RuleFor(x => x.AnyIp).IpAddress();
        validator.RuleFor(x => x.V4).Ipv4();
        validator.RuleFor(x => x.V6).Ipv6();
        validator.RuleFor(x => x.Letters).Alpha();
        validator.RuleFor(x => x.AlphaNum).AlphaNumeric();
        validator.RuleFor(x => x.Slug).AlphaDash();
        validator.RuleFor(x => x.Lower).Lowercase();
        validator.RuleFor(x => x.Upper).Uppercase();

        Assert.True(validator.Validate(new FormatSample(null, null, null, null, null, null, null, null, null, null, null, null)).IsValid);
        Assert.True(validator.Validate(new FormatSample(
            "http://example.com/a",
            "https://example.com/b",
            "0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10",
            "01ARZ3NDEKTSV4RRFFQ69G5FAV",
            "2001:db8::1",
            "192.168.1.10",
            "::1",
            "Alpha",
            "Alpha123",
            "alpha_1-2",
            "lower-1",
            "UPPER-1")).IsValid);

        var failed = validator.Validate(new FormatSample(
            "ftp://example.com",
            "http://example.com",
            "0195c8e05c4a7f2a8b1d4f6a9c3e2b10",
            "81ARZ3NDEKTSV4RRFFQ69G5FAV",
            "12345",
            "::1",
            "127.0.0.1",
            "a1",
            "a-1",
            "a 1",
            "Abc",
            "aBC"));

        Assert.Equal("The web field must be a valid URL.", ErrorFor(failed, "web"));
        Assert.Equal("The secure web field must be a valid URL.", ErrorFor(failed, "secure_web"));
        Assert.Equal("The id field must be a valid UUID.", ErrorFor(failed, "id"));
        Assert.Equal("The ulid value field must be a valid ULID.", ErrorFor(failed, "ulid_value"));
        Assert.Equal("The any ip field must be a valid IP address.", ErrorFor(failed, "any_ip"));
        Assert.Equal("The v4 field must be a valid IPv4 address.", ErrorFor(failed, "v4"));
        Assert.Equal("The v6 field must be a valid IPv6 address.", ErrorFor(failed, "v6"));
        Assert.Equal("The letters field must only contain letters.", ErrorFor(failed, "letters"));
        Assert.Equal("The alpha num field must only contain letters and numbers.", ErrorFor(failed, "alpha_num"));
        Assert.Equal("The slug field must only contain letters, numbers, dashes, and underscores.", ErrorFor(failed, "slug"));
        Assert.Equal("The lower field must be lowercase.", ErrorFor(failed, "lower"));
        Assert.Equal("The upper field must be uppercase.", ErrorFor(failed, "upper"));

        var edge = validator.Validate(new FormatSample(
            "not a url",
            "https://",
            "bad",
            "01ARZ3NDEKTSV4RRFFQ69G5FAI",
            "fe80::1%eth0",
            "12345",
            "",
            "",
            "",
            "",
            "ok",
            "OK"));
        Assert.False(edge.IsValid);
        Assert.Equal("The ulid value field must be a valid ULID.", ErrorFor(edge, "ulid_value"));
        Assert.Equal("The any ip field must be a valid IP address.", ErrorFor(edge, "any_ip"));
        Assert.Equal("The v4 field must be a valid IPv4 address.", ErrorFor(edge, "v4"));
        Assert.Equal("The v6 field must be a valid IPv6 address.", ErrorFor(edge, "v6"));
    }

    [Fact]
    public async Task ValueRulesValidateInNotInProhibitedExistsAndUnique()
    {
        var existsCalls = 0;
        var validator = new InlineValidator<ValueSample>();
        validator.RuleFor(x => x.Role).In("admin", "editor");
        validator.RuleFor(x => x.IgnoreCaseRole).In(["admin", "editor"], StringComparer.OrdinalIgnoreCase);
        validator.RuleFor(x => x.Banned).NotIn("root", "system");
        validator.RuleFor(x => x.IgnoreCaseBanned).NotIn(["root"], StringComparer.OrdinalIgnoreCase);
        validator.RuleFor(x => x.BlockedText).Prohibited();
        validator.RuleFor(x => x.BlockedList).Prohibited();
        validator.RuleFor(x => x.BlockedPatch).Prohibited();
        validator.RuleFor(x => x.BlockedObject).Prohibited();
        validator.RuleFor(x => x.AccountId).ExistsAsync((id, _) =>
        {
            existsCalls++;
            return Task.FromResult(id == "acc-1");
        });
        validator.RuleFor(x => x.Email).UniqueAsync((sample, email, _) =>
            Task.FromResult(email != "taken@example.com" && sample.Role != "dup"));

        var valid = new ValueSample(null, "ADMIN", null, "user", "", [], default, null, null, null);
        var ct = TestContext.Current.CancellationToken;
        Assert.True((await validator.ValidateAsync(valid, ct)).IsValid);
        Assert.Equal(0, existsCalls);

        var okAsync = new ValueSample("admin", "editor", "guest", "guest", null, null, default, null, "acc-1", "free@example.com");
        Assert.True((await validator.ValidateAsync(okAsync, ct)).IsValid);
        Assert.Equal(1, existsCalls);

        var invalid = new ValueSample(
            "guest",
            "guest",
            "root",
            "ROOT",
            "sent",
            ["x"],
            PatchFields.Set<string?>(null),
            42,
            "missing",
            "taken@example.com");
        var failed = await validator.ValidateAsync(invalid, ct);
        Assert.Equal("The selected role is invalid.", ErrorFor(failed, "role"));
        Assert.Equal("The selected ignore case role is invalid.", ErrorFor(failed, "ignore_case_role"));
        Assert.Equal("The selected banned is invalid.", ErrorFor(failed, "banned"));
        Assert.Equal("The selected ignore case banned is invalid.", ErrorFor(failed, "ignore_case_banned"));
        Assert.Equal("The blocked text field is prohibited.", ErrorFor(failed, "blocked_text"));
        Assert.Equal("The blocked list field is prohibited.", ErrorFor(failed, "blocked_list"));
        Assert.Equal("The blocked patch field is prohibited.", ErrorFor(failed, "blocked_patch"));
        Assert.Equal("The blocked object field is prohibited.", ErrorFor(failed, "blocked_object"));
        Assert.Equal("The selected account id is invalid.", ErrorFor(failed, "account_id"));
        Assert.Equal("The email has already been taken.", ErrorFor(failed, "email"));
    }

    [Fact]
    public async Task ValueRuleSingleArgUniqueAndInstanceExistsOverloadsWork()
    {
        var validator = new InlineValidator<AsyncPair>();
        validator.RuleFor(x => x.ParentId).ExistsAsync((model, id, _) => Task.FromResult(id == model.Expected));
        validator.RuleFor(x => x.Slug).UniqueAsync((slug, _) => Task.FromResult(slug != "taken"));

        var ct = TestContext.Current.CancellationToken;
        Assert.True((await validator.ValidateAsync(new AsyncPair("p1", "p1", "fresh"), ct)).IsValid);
        var bad = await validator.ValidateAsync(new AsyncPair("p2", "p1", "taken"), ct);
        Assert.Equal("The selected parent id is invalid.", ErrorFor(bad, "parent_id"));
        Assert.Equal("The slug has already been taken.", ErrorFor(bad, "slug"));
    }

    private static string? ErrorFor(FluentValidation.Results.ValidationResult result, string property) =>
        result.Errors.FirstOrDefault(error => error.PropertyName == property)?.ErrorMessage;

    private enum SampleKind
    {
        Alpha,
        Beta,
    }

    private sealed record BuiltInSample(
        string Password,
        string Confirm,
        string Other,
        string? MustBeNull,
        string MustBeEmpty,
        decimal Amount,
        string Card,
        string Kind);

    private sealed record RenamedPayload(
        [property: JsonPropertyName("x-api-key")] string ApiKey,
        [property: JsonPropertyName("display-name")] PatchField<string> DisplayName);

    private sealed record CollectionSample(
        string[]? Min,
        string[]? Exact,
        string[]? Between,
        string[]? Unique,
        string[]? CaseUnique);

    private sealed record FormatSample(
        string? Web,
        string? SecureWeb,
        string? Id,
        string? UlidValue,
        string? AnyIp,
        string? V4,
        string? V6,
        string? Letters,
        string? AlphaNum,
        string? Slug,
        string? Lower,
        string? Upper);

    private sealed record ValueSample(
        string? Role,
        string? IgnoreCaseRole,
        string? Banned,
        string? IgnoreCaseBanned,
        string? BlockedText,
        string[]? BlockedList,
        PatchField<string?> BlockedPatch,
        object? BlockedObject,
        string? AccountId,
        string? Email);

    private sealed record AsyncPair(string ParentId, string Expected, string Slug);

    private sealed record StreamSample(IEnumerable<string> Items, string[] ZeroMin);
}

using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class RuleMatrixTests
{
    public RuleMatrixTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    public static TheoryData<string, string, object?, object?> StringRuleCases => new()
    {
        { "email", "email:rfc,strict,filter", "ada@example.com", "bad..dot@example.com" },
        { "url", "url:https", "https://larasharp.dev", "http://larasharp.dev" },
        { "uuid", "uuid:4", "550e8400-e29b-41d4-a716-446655440000", "not-a-uuid" },
        { "ulid", "ulid", "01ARZ3NDEKTSV4RRFFQ69G5FAV", "bad-ulid" },
        { "ip", "ip", "192.168.1.1", "999.1.1.1" },
        { "ipv4", "ipv4", "10.0.0.1", "::1" },
        { "ipv6", "ipv6", "2001:db8::1", "10.0.0.1" },
        { "mac_address", "mac_address", "00:1A:2B:3C:4D:5E", "00:1A:2B" },
        { "hex_color", "hex_color", "#ff00aa", "ff00aa" },
        { "json", "json", """{"ok":true}""", "{bad" },
        { "timezone", "timezone", "UTC", "Mars/Olympus" },
        { "alpha", "alpha:ascii", "Hello", "Hello1" },
        { "alpha_num", "alpha_num:ascii", "Hello123", "Hello-1" },
        { "alpha_dash", "alpha_dash:ascii", "a_b-1", "a b" },
        { "ascii", "ascii", "abc123!", "caf\u00e9" },
        { "lowercase", "lowercase", "hello", "Hello" },
        { "uppercase", "uppercase", "HELLO", "Hello" },
        { "starts_with", "starts_with:pre_,ok_", "ok_1", "no_1" },
        { "doesnt_start_with", "doesnt_start_with:bad_", "good_1", "bad_1" },
        { "ends_with", "ends_with:.png,.jpg", "a.png", "a.gif" },
        { "doesnt_end_with", "doesnt_end_with:.exe", "a.txt", "a.exe" },
        { "regex", "regex:/^[a-z]{3}$/", "abc", "123" },
        { "not_regex", "not_regex:/^bad/", "good", "bad1" },
        { "in", "in:red,blue", "red", "RED" },
        { "not_in", "not_in:banned,blocked", "active", "banned" },
        { "date", "date", "2026-05-01", "not-a-date" },
        { "date_format_php", "date_format:Y-m-d H:i:s", "2026-05-01 14:30:00", "2026/05/01" },
        { "after", "after:2025-01-01", "2026-01-01", "2024-01-01" },
        { "after_or_equal", "after_or_equal:2025-01-01", "2025-01-01", "2024-12-31" },
        { "before", "before:2030-01-01", "2026-01-01", "2031-01-01" },
        { "before_or_equal", "before_or_equal:2030-01-01", "2030-01-01", "2030-01-02" },
        { "date_equals", "date_equals:2026-05-01", "2026-05-01", "2026-05-02" },
        { "min_str", "min:3", "abc", "ab" },
        { "max_str", "max:3", "abc", "abcd" },
        { "size_str", "size:3", "abc", "ab" },
        { "between_str", "between:2,4", "abc", "abcde" },
        { "password", "password", "Str0ng!Pass", "123" },
    };

    [Theory]
    [MemberData(nameof(StringRuleCases))]
    public async Task StringRulesWorkInBothTypedAndDynamicValidators(string name, string rule, object? valid, object? invalid)
    {
        Assert.NotEmpty(name);
        var ct = TestContext.Current.CancellationToken;
        IValidator<StringBox> typed = new SingleStringValidator(rule);

        Assert.True((await typed.ValidateAsync(new StringBox((string?)valid), ct)).IsValid);
        Assert.False((await typed.ValidateAsync(new StringBox((string?)invalid), ct)).IsValid);

        var dynRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["value"] = rule };
        var dynValid = await DynamicValidator.Make(new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = valid }, dynRules).CheckAsync(ct);
        var dynInvalid = await DynamicValidator.Make(new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = invalid }, dynRules).CheckAsync(ct);

        Assert.True(dynValid.IsValid);
        Assert.True(dynInvalid.Fails);
    }

    [Fact]
    public async Task NumericCollectionCrossFieldAndStructuredRulesWorkInBothValidators()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<MatrixModel> typed = new MatrixValidator();

        var good = new MatrixModel(
            Count: 10,
            Price: 12.50m,
            Pin: "1234",
            Secret: "Secret1!",
            SecretConfirmation: "Secret1!",
            Other: "diff",
            MinVal: 5,
            MaxVal: 10,
            Flag: true,
            Agreed: "yes",
            Refused: "no",
            Role: "admin",
            Roles: ["admin", "user"],
            Tags: ["a", "b"],
            Meta: new Dictionary<string, string>(StringComparer.Ordinal) { ["k1"] = "v1", ["k2"] = "v2" },
            Status: Color.Green,
            Choice: "ada@example.com",
            Items: ["alpha", "beta"]);
        Assert.True((await typed.ValidateAsync(good, ct)).IsValid);

        var bad = good with
        {
            Count = 3,
            Price = 12.123m,
            Pin = "12",
            SecretConfirmation = "secret1!",
            Other = "Secret1!",
            MaxVal = 3,
            Agreed = "no",
            Refused = "yes",
            Role = "guest",
            Tags = ["a", "a"],
            Meta = new Dictionary<string, string>(StringComparer.Ordinal) { ["other"] = "v" },
            Status = Color.Red,
            Choice = "not-email-or-uuid",
            Items = ["ok", "123"],
        };
        var typedResult = await typed.ValidateAsync(bad, ct);
        Assert.False(typedResult.IsValid);
        Assert.Contains(typedResult.Errors, static e => e.PropertyName == "secret" && e.ErrorMessage.Contains("confirmation", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(typedResult.Errors, static e => e.PropertyName == "max_val" && e.ErrorMessage.Contains("greater than", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(typedResult.Errors, static e => e.PropertyName == "role" && e.ErrorMessage.Contains("allowed values", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(typedResult.Errors, static e => e.PropertyName == "meta");
        Assert.Contains(typedResult.Errors, static e => e.PropertyName == "status");
        Assert.Contains(typedResult.Errors, static e => e.PropertyName == "choice");
        Assert.Contains(typedResult.Errors, static e => e.PropertyName == "items.1");

        var dynRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["count"] = [Rule.Required(), Rule.Integer(), Rule.MultipleOf(5), Rule.Between(5, 20)],
            ["price"] = [Rule.Required(), Rule.Numeric(), Rule.Decimal(1, 2)],
            ["pin"] = [Rule.Digits(4), Rule.MinDigits(4), Rule.MaxDigits(4), Rule.DigitsBetween(3, 5)],
            ["secret"] = [Rule.Confirmed(), Rule.Password().Min(6).Letters().MixedCase().Numbers().Symbols()],
            ["other"] = [Rule.Different("secret")],
            ["max_val"] = [Rule.Gt("min_val"), Rule.Gte("min_val")],
            ["min_val"] = [Rule.Lt("max_val"), Rule.Lte("max_val")],
            ["flag"] = [Rule.Boolean(strict: true)],
            ["agreed"] = [Rule.Accepted()],
            ["refused"] = [Rule.Declined()],
            ["role"] = [Rule.InArray("roles.*")],
            ["tags"] = [Rule.Array(), Rule.List(), Rule.Distinct().Strict(), Rule.Contains("a"), Rule.DoesntContain("z")],
            ["meta"] = [Rule.RequiredArrayKeys("k1", "k2"), Rule.InArrayKeys("k1", "x")],
            ["status"] = [Rule.Enum<Color>().Only(Color.Green, Color.Blue)],
            ["choice"] = [Rule.AnyOf(Rule.Email(), Rule.Uuid())],
            ["items"] = [Rule.ForEach("alpha")],
        };
        var dynGood = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["count"] = 10,
            ["price"] = 12.50m,
            ["pin"] = "1234",
            ["secret"] = "Secret1!",
            ["secret_confirmation"] = "Secret1!",
            ["other"] = "diff",
            ["min_val"] = 5,
            ["max_val"] = 10,
            ["flag"] = true,
            ["agreed"] = "yes",
            ["refused"] = "no",
            ["role"] = "admin",
            ["roles"] = new[] { "admin", "user" },
            ["tags"] = new[] { "a", "b" },
            ["meta"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["k1"] = "v1", ["k2"] = "v2" },
            ["status"] = 1,
            ["choice"] = "550e8400-e29b-41d4-a716-446655440000",
            ["items"] = new[] { "alpha", "beta" },
        };
        var dynResult = await DynamicValidator.Make(dynGood, dynRules).CheckAsync(ct);
        Assert.True(dynResult.IsValid);
    }

    private enum Color { Red = 0, Green = 1, Blue = 2 }

    private sealed record StringBox(string? Value);

    private sealed class SingleStringValidator(string rule) : Validator<StringBox>
    {
        protected override void Rules(RuleBuilder<StringBox> rules) => rules.Field(x => x.Value, rule);
    }

    private sealed record MatrixModel(
        int Count,
        decimal Price,
        string Pin,
        string Secret,
        string SecretConfirmation,
        string Other,
        int MinVal,
        int MaxVal,
        bool Flag,
        string Agreed,
        string Refused,
        string Role,
        List<string> Roles,
        List<string> Tags,
        Dictionary<string, string> Meta,
        Color Status,
        string Choice,
        List<string> Items);

    private sealed class MatrixValidator : Validator<MatrixModel>
    {
        protected override void Rules(RuleBuilder<MatrixModel> rules)
        {
            rules.Field(x => x.Count, [Rule.Required(), Rule.Integer(), Rule.MultipleOf(5), Rule.Between(5, 20)]);
            rules.Field(x => x.Price, [Rule.Required(), Rule.Numeric(), Rule.Decimal(1, 2)]);
            rules.Field(x => x.Pin, [Rule.Digits(4), Rule.MinDigits(4), Rule.MaxDigits(4), Rule.DigitsBetween(3, 5)]);
            rules.Field(x => x.Secret, [Rule.Confirmed(), Rule.Password().Min(6).Letters().MixedCase().Numbers().Symbols()]);
            rules.Field(x => x.Other, [Rule.Different("secret")]);
            rules.Field(x => x.MaxVal, [Rule.Gt("min_val"), Rule.Gte("min_val")]);
            rules.Field(x => x.MinVal, [Rule.Lt("max_val"), Rule.Lte("max_val")]);
            rules.Field(x => x.Flag, [Rule.Boolean(strict: true)]);
            rules.Field(x => x.Agreed, [Rule.Accepted()]);
            rules.Field(x => x.Refused, [Rule.Declined()]);
            rules.Field(x => x.Role, [Rule.InArray("roles.*")]);
            rules.Field(x => x.Tags, [Rule.Array(), Rule.List(), Rule.Distinct().Strict(), Rule.Contains("a"), Rule.DoesntContain("z")]);
            rules.Field(x => x.Meta, [Rule.RequiredArrayKeys("k1", "k2"), Rule.InArrayKeys("k1", "x")]);
            rules.Field(x => x.Status, [Rule.Enum<Color>().Only(Color.Green, Color.Blue)]);
            rules.Field(x => x.Choice, [Rule.AnyOf(Rule.Email(), Rule.Uuid())]);
            rules.Field(x => x.Items, [Rule.ForEach("alpha")]);
        }
    }
}

using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class DynamicValidatorEdgeCasesTests
{
    public DynamicValidatorEdgeCasesTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task ExcludeWorksInTypedValidatorInsideWhenAndPerWildcardItem()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<ExcludeModel> typed = new ExcludeTypedValidator();
        Assert.True((await typed.ValidateAsync(new ExcludeModel("x", ""), ct)).IsValid);
        Assert.False((await typed.ValidateAsync(new ExcludeModel("y", ""), ct)).IsValid);

        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["items"] = new object?[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "x", ["v"] = "" },
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "y", ["v"] = "ok" },
            },
            ["hidden"] = "",
        };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["items.*.type"] = "required",
            ["items.*.v"] = "exclude_if:items.*.type,x|required",
            ["hidden"] = [Rule.When(true, "exclude"), Rule.Required()],
        };
        var result = await DynamicValidator.Make(data, rules).CheckAsync(ct);
        Assert.True(result.IsValid);
        var validated = result.Validated();
        Assert.False(validated.ContainsKey("hidden"));
        var items = Assert.IsType<List<object?>>(validated["items"]);
        var first = Assert.IsType<Dictionary<string, object?>>(items[0]);
        var second = Assert.IsType<Dictionary<string, object?>>(items[1]);
        Assert.False(first.ContainsKey("v"));
        Assert.Equal("ok", second["v"]);
    }

    [Fact]
    public async Task ValidatedStripsUndeclaredAndExcludedKeysDeepCopiesAndThrowsOnFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var inner = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["a"] = "ok",
            ["secret"] = "leak",
            ["drop"] = "gone",
        };
        var data = new Dictionary<string, object?>(StringComparer.Ordinal) { ["u"] = inner };
        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["u"] = "required|array",
            ["u.a"] = "required|string",
            ["u.drop"] = "exclude",
        };
        var result = await DynamicValidator.Make(data, rules).CheckAsync(ct);
        var validated = result.Validated();
        var u = Assert.IsType<Dictionary<string, object?>>(validated["u"]);
        Assert.Equal("ok", u["a"]);
        Assert.False(u.ContainsKey("secret"));
        Assert.False(u.ContainsKey("drop"));

        u["a"] = "mutated";
        Assert.Equal("ok", inner["a"]);

        var failed = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["a"] = "" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["a"] = "required|email|min:10" })
            .StopOnFirstFailure()
            .CheckAsync(ct);
        Assert.True(failed.Fails);
        Assert.Single(failed.Errors);
        Assert.Single(failed.Errors["a"]);
        Assert.Throws<HttpException>(() => failed.Validated());
    }

    [Fact]
    public async Task DotWildcardPathsHandleNumericIndicesDictWildcardsNestedListsMissingLeavesAndNestedModels()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["items"] = new object?[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["sku"] = "A1" },
                new Dictionary<string, object?>(StringComparer.Ordinal) { },
            },
            ["prefs"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["theme"] = "dark", ["lang"] = "en" },
            ["m"] = new object?[] { new object?[] { 1, 2 }, new object?[] { 3, 4 } },
            ["map"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["5"] = "five", ["-1"] = "neg" },
        };
        var rules = MapRules(
            ("items.0.sku", "required|string"),
            ("items.*.sku", "required|string"),
            ("prefs.*", "required|alpha"),
            ("m.*.*", "required|integer"),
            ("map.5", "required|string"),
            ("map.-1", "required|string"));
        var check = await DynamicValidator.Make(data, rules).CheckAsync(ct);
        Assert.True(check.Fails);
        Assert.True(check.Errors.ContainsKey("items.1.sku"));
        Assert.False(check.Errors.ContainsKey("items.*.sku"));

        ((Dictionary<string, object?>)((object?[])data["items"]!)[1]!)["sku"] = "B2";
        var ok = await DynamicValidator.Make(data, rules).ValidateAsync(ct);
        var prefs = Assert.IsType<Dictionary<string, object?>>(ok["prefs"]);
        Assert.Equal("dark", prefs["theme"]);
        var matrix = Assert.IsType<List<object?>>(ok["m"]);
        Assert.IsType<List<object?>>(matrix[0]);
        var map = Assert.IsType<Dictionary<string, object?>>(ok["map"]);
        Assert.Equal("five", map["5"]);
        Assert.Equal("neg", map["-1"]);

        IValidator<NestedAddressOrder> nested = new NestedAddressValidator();
        Assert.True((await nested.ValidateAsync(new NestedAddressOrder(new Address("Austin", "pw", "pw"), "Austin"), ct)).IsValid);
        Assert.False((await nested.ValidateAsync(new NestedAddressOrder(new Address("Austin", "pw", "other"), "Dallas"), ct)).IsValid);
    }

    [Fact]
    public async Task HandlesJsonElementIFormFileExtremeDoubleAndNumericStringBounds()
    {
        var ct = TestContext.Current.CancellationToken;
        using var doc = JsonDocument.Parse("""{"email":"ada@example.com","age":"50","bad_email":123,"big":1e300}""");
        var jsonData = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["email"] = doc.RootElement.GetProperty("email"),
            ["age"] = doc.RootElement.GetProperty("age"),
            ["bad_email"] = doc.RootElement.GetProperty("bad_email"),
            ["big"] = doc.RootElement.GetProperty("big"),
            ["nan"] = double.NaN,
            ["inf"] = double.PositiveInfinity,
        };
        var jsonRules = MapRules(
            ("email", "required|email"),
            ("age", "integer|max:10"),
            ("bad_email", "email"),
            ("big", "numeric|max:100"),
            ("nan", "numeric|max:100"),
            ("inf", "numeric|max:100"));
        var res = await DynamicValidator.Make(jsonData, jsonRules).CheckAsync(ct);
        Assert.True(res.Fails);
        Assert.False(res.Errors.ContainsKey("email"));
        Assert.True(res.Errors.ContainsKey("age"));
        Assert.True(res.Errors.ContainsKey("bad_email"));
        Assert.True(res.Errors.ContainsKey("big"));
        Assert.True(res.Errors.ContainsKey("nan"));
        Assert.True(res.Errors.ContainsKey("inf"));

        var fileBytes = new byte[2048];
        var formFile = new FormFile(new MemoryStream(fileBytes), 0, fileBytes.Length, "doc", "notes.txt")
        {
            Headers = new HeaderDictionary(),
            ContentType = "text/plain",
        };
        var fileRules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["doc"] = "file|extensions:txt|max:1",
            ["not_file"] = "file",
        };
        var fileCheck = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["doc"] = formFile, ["not_file"] = "hello" },
            fileRules).CheckAsync(ct);
        Assert.True(fileCheck.Fails);
        Assert.True(fileCheck.Errors.ContainsKey("doc"));
        Assert.True(fileCheck.Errors.ContainsKey("not_file"));

        IValidator<ExtremeDoubleModel> dblValidator = new ExtremeDoubleValidator();
        Assert.False((await dblValidator.ValidateAsync(new ExtremeDoubleModel(1e300, double.NaN), ct)).IsValid);
    }

    private static Dictionary<string, RuleSpec> MapRules(params (string Key, RuleSpec Spec)[] entries) =>
        entries.ToDictionary(static e => e.Key, static e => e.Spec, StringComparer.Ordinal);

    private sealed record ExcludeModel(string Type, string Secret);

    private sealed class ExcludeTypedValidator : Validator<ExcludeModel>
    {
        protected override void Rules(RuleBuilder<ExcludeModel> rules) =>
            rules.Field(x => x.Secret, "exclude_if:type,x|required");
    }

    private sealed record Address(string City, string Password, string PasswordConfirmation);

    private sealed record NestedAddressOrder(Address Addr, string BillingCity);

    private sealed class NestedAddressValidator : Validator<NestedAddressOrder>
    {
        protected override void Rules(RuleBuilder<NestedAddressOrder> rules) =>
            rules.Field(x => x.BillingCity, "same:addr.city");
    }

    private sealed record ExtremeDoubleModel(double Amount, double Ratio);

    private sealed class ExtremeDoubleValidator : Validator<ExtremeDoubleModel>
    {
        protected override void Rules(RuleBuilder<ExtremeDoubleModel> rules)
        {
            rules.Field(x => x.Amount, "max:100");
            rules.Field(x => x.Ratio, "between:0,1");
        }
    }
}

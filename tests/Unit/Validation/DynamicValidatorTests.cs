using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class DynamicValidatorTests
{
    public DynamicValidatorTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task ValidatesNestedDotPathsWildcardsAndBuildsValidatedPayload()
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["user"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["email"] = "ada@example.com",
                ["extra"] = "ignored",
            },
            ["tags"] = new[] { "csharp", "laravel" },
            ["items"] = new object?[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["sku"] = "SKU-1", ["note"] = "ignored" },
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["sku"] = "SKU-2" },
            },
            ["internal_flag"] = "secret",
            ["unvalidated"] = 123,
        };

        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["user.email"] = "required|email",
            ["tags.*"] = "required|alpha",
            ["items.*.sku"] = [Rule.Required(), Rule.Max(20)],
            ["internal_flag"] = "exclude|required",
        };

        var validated = await DynamicValidator.Make(data, rules).ValidateAsync(TestContext.Current.CancellationToken);

        Assert.False(validated.ContainsKey("internal_flag"));
        Assert.False(validated.ContainsKey("unvalidated"));
        var user = Assert.IsType<Dictionary<string, object?>>(validated["user"]);
        Assert.Equal("ada@example.com", user["email"]);
        Assert.False(user.ContainsKey("extra"));

        var tags = Assert.IsType<List<object?>>(validated["tags"]);
        Assert.Equal(["csharp", "laravel"], tags);

        var items = Assert.IsType<List<object?>>(validated["items"]);
        Assert.Equal(2, items.Count);
        var firstItem = Assert.IsType<Dictionary<string, object?>>(items[0]);
        Assert.Equal("SKU-1", firstItem["sku"]);
        Assert.False(firstItem.ContainsKey("note"));
    }

    [Fact]
    public async Task ThrowsHttp422OnValidateAsyncFailureAndHonorsStopOnFirstFailure()
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["user"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["email"] = "not-an-email" },
            ["items"] = new object?[]
            {
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["sku"] = "" },
            },
        };

        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["user.email"] = "required|email",
            ["items.*.sku"] = "required",
        };

        var messages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["user.email.email"] = "Invalid :attribute.",
        };

        var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["user.email"] = "contact email",
        };

        var ex = await Assert.ThrowsAsync<HttpException>(() =>
            DynamicValidator.Make(data, rules, messages, attributes).ValidateAsync(TestContext.Current.CancellationToken));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, ex.Status);
        Assert.Equal(["Invalid contact email."], ex.Errors!["user.email"]);
        Assert.True(ex.Errors.ContainsKey("items.0.sku"));

        var stopped = await DynamicValidator.Make(data, rules).StopOnFirstFailure()
            .CheckAsync(TestContext.Current.CancellationToken);
        Assert.True(stopped.Fails);
        Assert.Single(stopped.Errors);
    }

    [Fact]
    public async Task SupportsExcludeIfWhenAnyOfAndCustomRules()
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "personal",
            ["company_tax_id"] = "",
            ["identifier"] = "550e8400-e29b-41d4-a716-446655440000",
            ["code"] = "valid",
        };

        var rules = new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
        {
            ["type"] = "required|in:personal,business",
            ["company_tax_id"] = [Rule.ExcludeIf("type", "personal"), Rule.Required()],
            ["identifier"] = [Rule.AnyOf("email", Rule.Uuid())],
            ["code"] = [Rule.When(true, Rule.Custom((_, v, fail) =>
            {
                if (v is not string s || s != "valid")
                {
                    fail("Code must equal valid.");
                }
            }))],
        };

        var result = await DynamicValidator.Make(data, rules).CheckAsync(TestContext.Current.CancellationToken);
        Assert.True(result.IsValid);
        var validated = result.Validated();
        Assert.False(validated.ContainsKey("company_tax_id"));
        Assert.Equal("personal", validated["type"]);
        Assert.Equal("550e8400-e29b-41d4-a716-446655440000", validated["identifier"]);
    }
}

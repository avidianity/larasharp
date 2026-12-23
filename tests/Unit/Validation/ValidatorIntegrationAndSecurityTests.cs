using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class ValidatorIntegrationAndSecurityTests
{
    public ValidatorIntegrationAndSecurityTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task ProjectsOpenApiSchemaConstraintsAndRunsPreflightCheck()
    {
        var ct = TestContext.Current.CancellationToken;
        var sample = new OpenApiSamplePayload("a@b.com", "admin", 50, "ABC", SampleStatus.Active);
        var validatorInstance = new OpenApiSampleValidator();
        Assert.True((await ((IValidator<OpenApiSamplePayload>)validatorInstance).ValidateAsync(sample, ct)).IsValid);

        var services = new ServiceCollection();
        new ValidationServiceProvider().Register(services);
        services.AddScoped<IValidator<OpenApiSamplePayload>>(_ => validatorInstance);
        services.AddScoped<IValidator>(_ => validatorInstance);
        await using var sp = services.BuildServiceProvider();

        var transformer = new ValidationSchemaTransformer();
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
            {
                ["email"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["role"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["score"] = new OpenApiSchema { Type = JsonSchemaType.Number },
                ["code"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.String },
            },
        };
        var jsonTypeInfo = JsonSerializerOptions.Default.GetTypeInfo<OpenApiSamplePayload>();
        var context = new OpenApiSchemaTransformerContext
        {
            DocumentName = "v1",
            JsonTypeInfo = jsonTypeInfo,
            JsonPropertyInfo = null,
            ParameterDescription = null,
            ApplicationServices = sp,
        };

        await transformer.TransformAsync(schema, context, ct);

        Assert.Contains("email", schema.Required!);
        Assert.Equal("email", ((OpenApiSchema)schema.Properties["email"]).Format);
        Assert.Equal(255, ((OpenApiSchema)schema.Properties["email"]).MaxLength);
        Assert.Equal(2, ((OpenApiSchema)schema.Properties["role"]).Enum!.Count);
        Assert.Equal("0", ((OpenApiSchema)schema.Properties["score"]).Minimum);
        Assert.Equal("100", ((OpenApiSchema)schema.Properties["score"]).Maximum);
        Assert.Equal("^[A-Z]{3}$", ((OpenApiSchema)schema.Properties["code"]).Pattern);
        Assert.Equal(2, ((OpenApiSchema)schema.Properties["status"]).Enum!.Count);

        var badServices = new ServiceCollection();
        new ValidationServiceProvider().Register(badServices);
        badServices.AddScoped<IValidator>(_ => new BrokenRuleValidator());
        await using var badSp = badServices.BuildServiceProvider();
        var preflight = badSp.GetRequiredService<IPreflightCheck>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => preflight.CheckAsync(badSp, ct));
    }

    [Fact]
    public async Task HandlesRegexTimeoutAndConcurrentFirstUseCompilation()
    {
        var ct = TestContext.Current.CancellationToken;
        IValidator<EvilRegexModel> evilRegex = new EvilRegexValidator();
        var evilInput = new string('a', 40) + "!";
        var result = await evilRegex.ValidateAsync(new EvilRegexModel(evilInput), ct);
        Assert.False(result.IsValid);

        var shared = new ConcurrentValidator();
        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => ((IValidator<ConcurrentModel>)shared).Validate(new ConcurrentModel("ok")), ct))
            .ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.All(results, static r => Assert.True(r.IsValid));
    }

    [Fact]
    public void ParsesApostrophesCsvQuotesSpacedRegexAndValidatesSqlIdentifiers()
    {
        var apostrophe = RuleParser.Parse("in:O'Brien,Smith|required");
        Assert.Equal(2, apostrophe.Count);
        Assert.Equal(["O'Brien", "Smith"], apostrophe[0].Parameters);
        Assert.Equal("required", apostrophe[1].Name);

        var csvQuote = RuleParser.Parse("""in:"a""b",c""");
        Assert.Single(csvQuote);
        Assert.Equal(["a\"b", "c"], csvQuote[0].Parameters);

        var spacedRegex = RuleParser.Parse("regex: /a|b/|required");
        Assert.Equal(2, spacedRegex.Count);
        Assert.Equal(["/a|b/"], spacedRegex[0].Parameters);
        Assert.Equal("required", spacedRegex[1].Name);

        Assert.Throws<ArgumentException>(() => Rule.Exists("users; DROP TABLE users"));
        Assert.Throws<ArgumentException>(() => Rule.Exists("users", "id--"));
        Assert.Throws<ArgumentException>(() => Rule.Unique("users").Ignore(1, "id; --"));
        Assert.Throws<ArgumentException>(() => Rule.Unique("users").Where("role = 1 OR 1=1", "x"));
        Assert.Throws<ArgumentException>(() => Rule.Unique("users").WithoutTrashed("deleted_at;"));
        Assert.Equal("public.users", Rule.Exists("public.users", "email").Table);
    }

    private enum SampleStatus { Active, Archived }

    private sealed record OpenApiSamplePayload(string Email, string Role, double Score, string Code, SampleStatus Status);

    private sealed class OpenApiSampleValidator : Validator<OpenApiSamplePayload>
    {
        protected override void Rules(RuleBuilder<OpenApiSamplePayload> rules)
        {
            rules.Field(x => x.Email, "required|email|max:255");
            rules.Field(x => x.Role, "in:admin,member");
            rules.Field(x => x.Score, "between:0,100");
            rules.Field(x => x.Code, "regex:/^[A-Z]{3}$/");
            rules.Field(x => x.Status, [Rule.Enum<SampleStatus>()]);
        }
    }

    private readonly record struct BrokenRuleModel(string Value);

    private sealed class BrokenRuleValidator : Validator<BrokenRuleModel>
    {
        protected override void Rules(RuleBuilder<BrokenRuleModel> rules) => rules.Field(x => x.Value, "not_a_real_rule");
    }

    private sealed record EvilRegexModel(string Value);

    private sealed class EvilRegexValidator : Validator<EvilRegexModel>
    {
        protected override void Rules(RuleBuilder<EvilRegexModel> rules) => rules.Field(x => x.Value, "regex:/^(a+)+$/");
    }

    private sealed record ConcurrentModel(string Value);

    private sealed class ConcurrentValidator : Validator<ConcurrentModel>
    {
        protected override void Rules(RuleBuilder<ConcurrentModel> rules) => rules.Field(x => x.Value, "required|min:2");
    }
}

using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class ValidatorBaseTests
{
    public ValidatorBaseTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task RunsFullFormRequestLifecycleWithMessagesAndAttributes()
    {
        var steps = new List<string>();
        var services = BuildServices(new RegistrationValidator(steps));
        await using var sp = services.ConfigureAwait(false);
        var runner = services.GetRequiredService<IRequestValidator>();
        var ct = TestContext.Current.CancellationToken;

        var valid = new RegistrationPayload { Authorized = true, CustomerEmail = "  ada@example.com  ", Code = "OK-123" };
        Assert.Empty(await runner.ValidateAsync(valid, ct));
        Assert.Equal("ada@example.com", valid.CustomerEmail);
        Assert.Equal(["authorize", "prepare", "after", "passed"], steps);

        steps.Clear();
        var missing = new RegistrationPayload { Authorized = true, CustomerEmail = "", Code = "BAD" };
        var errors = await runner.ValidateAsync(missing, ct);
        Assert.Contains("Please provide an email address.", errors["customer_email"]);
        Assert.Contains("The email address field must be a valid email address.", errors["customer_email"]);
        Assert.Contains("The code must start with OK-.", errors["code"]);
        Assert.Equal(["authorize", "prepare", "after"], steps);

        steps.Clear();
        var blocked = new RegistrationPayload { Authorized = true, CustomerEmail = "ada@example.com", Code = "OK-BLOCKED" };
        var afterErrors = await runner.ValidateAsync(blocked, ct);
        Assert.Equal(["Code is blocked."], afterErrors["code"]);

        steps.Clear();
        var denied = new RegistrationPayload { Authorized = false, CustomerEmail = "ada@example.com", Code = "OK-1" };
        var forbidden = await Assert.ThrowsAsync<HttpException>(() => runner.ValidateAsync(denied, ct));
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.Status);
        Assert.Equal("Not allowed here.", forbidden.UserMessage);
    }

    [Fact]
    public async Task SupportsBailNullableSometimesEachPatchAndStopOnFirstFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var complex = new ComplexValidator();
        var services = BuildServices(complex);
        await using var sp = services.ConfigureAwait(false);
        var runner = services.GetRequiredService<IRequestValidator>();

        var ok = new ComplexPayload(
            Nickname: null,
            OptionalBio: null,
            Tags: ["alpha", "beta"],
            Items: [new LineItem("SKU-1", 2)],
            Title: default);
        Assert.Empty(await runner.ValidateAsync(ok, ct));

        var bad = new ComplexPayload(
            Nickname: "x",
            OptionalBio: "no",
            Tags: ["ok", ""],
            Items: [new LineItem("", 0)],
            Title: PatchFields.Set(""));
        var errors = await runner.ValidateAsync(bad, ct);
        Assert.Single(errors["nickname"]);
        Assert.True(errors.ContainsKey("optional_bio"));
        Assert.True(errors.ContainsKey("tags.1"));
        Assert.True(errors.ContainsKey("items.0.sku"));
        Assert.True(errors.ContainsKey("items.0.quantity"));
        Assert.True(errors.ContainsKey("title"));

        var stopServices = BuildServices(new StopFirstFormValidator());
        await using var stopSp = stopServices.ConfigureAwait(false);
        var stopRunner = stopServices.GetRequiredService<IRequestValidator>();
        var stopErrors = await stopRunner.ValidateAsync(new PairRequest("", ""), ct);
        Assert.Single(stopErrors);
        Assert.True(stopErrors.ContainsKey("first"));
    }

    [Fact]
    public void ExposesOpenApiCompatibleDescriptorAndSupportsServiceProviderDiscovery()
    {
        IValidator<RegistrationPayload> validator = new RegistrationValidator([]);
        var descriptor = validator.CreateDescriptor();
        var emailValidators = descriptor.GetValidatorsForMember("customer_email").Select(static v => v.Validator).ToList();

        Assert.Contains(emailValidators, static v => v is INotEmptyValidator);
        Assert.Contains(emailValidators, static v => v is IEmailValidator);
        Assert.Contains(emailValidators, static v => v is IMaximumLengthValidator);

        // Verify ValidationPreflightCheck can read unformatted error templates without throwing.
        foreach (var component in descriptor.Rules.SelectMany(static r => r.Components))
        {
            Assert.False(string.IsNullOrWhiteSpace(component.GetUnformattedErrorMessage()));
        }

        var services = new ServiceCollection();
        new ValidationServiceProvider(typeof(RegistrationValidator).Assembly).Register(services);
        Assert.Contains(services, static d => d.ServiceType == typeof(IValidator<RegistrationPayload>));
    }

    private static ServiceProvider BuildServices<T>(Validator<T> validator)
        where T : notnull =>
        new ServiceCollection()
            .AddSingleton(MessageCatalog.Load(AppContext.BaseDirectory))
            .AddRequestValidator(validator)
            .AddScoped<IRequestValidator, RequestValidator>()
            .BuildServiceProvider();

    private sealed class PrefixRule(string prefix) : ICustomRule
    {
        public ValueTask ValidateAsync(string attribute, object? value, Action<string> fail, CancellationToken cancellationToken = default)
        {
            if (value is string text && !text.StartsWith(prefix, StringComparison.Ordinal))
            {
                fail($"The {attribute} must start with {prefix}.");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class RegistrationPayload
    {
        public bool Authorized { get; set; }

        public string CustomerEmail { get; set; } = string.Empty;

        public string Code { get; set; } = string.Empty;
    }

    private sealed class RegistrationValidator : Validator<RegistrationPayload>
    {
        private readonly List<string> steps;

        public RegistrationValidator()
            : this([])
        {
        }

        public RegistrationValidator(List<string> steps)
        {
            this.steps = steps;
        }

        protected override string AuthorizationFailureMessage => "Not allowed here.";

        protected override ValueTask<bool> AuthorizeAsync(RegistrationPayload input, HttpContext? httpContext, CancellationToken cancellationToken)
        {
            steps.Add("authorize");
            return ValueTask.FromResult(input.Authorized);
        }

        protected override ValueTask PrepareForValidationAsync(RegistrationPayload input, CancellationToken cancellationToken)
        {
            steps.Add("prepare");
            input.CustomerEmail = input.CustomerEmail.Trim();
            return ValueTask.CompletedTask;
        }

        protected override void Rules(RuleBuilder<RegistrationPayload> rules)
        {
            rules.Field(x => x.CustomerEmail, "required|email|max:255");
            rules.Field(x => x.Code, [
                Rule.Required(),
                Rule.Custom(new PrefixRule("OK-")),
                Rule.CustomAsync((_, value, fail, _) =>
                {
                    if (value is string s && s.Contains(' ', StringComparison.Ordinal))
                    {
                        fail("No spaces allowed.");
                    }

                    return ValueTask.CompletedTask;
                }),
            ]);
        }

        protected override IReadOnlyDictionary<string, string> Messages() => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["customer_email.required"] = "Please provide an :attribute.",
        };

        protected override IReadOnlyDictionary<string, string> Attributes() => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["customer_email"] = "email address",
        };

        protected override ValueTask AfterAsync(RegistrationPayload input, ValidationErrors errors, CancellationToken cancellationToken)
        {
            steps.Add("after");
            if (!errors.Any && input.Code == "OK-BLOCKED")
            {
                errors.Add("code", "Code is blocked.");
            }

            return ValueTask.CompletedTask;
        }

        protected override ValueTask PassedValidationAsync(RegistrationPayload input, HttpContext? httpContext, CancellationToken cancellationToken)
        {
            steps.Add("passed");
            return ValueTask.CompletedTask;
        }
    }

    private sealed record LineItem(string Sku, int Quantity);

    private sealed record ComplexPayload(
        string? Nickname,
        string? OptionalBio,
        List<string> Tags,
        List<LineItem> Items,
        PatchField<string> Title);

    private sealed class ComplexValidator : Validator<ComplexPayload>
    {
        protected override void Rules(RuleBuilder<ComplexPayload> rules)
        {
            rules.Field(x => x.Nickname, "bail|nullable|min:3|regex:/^[A-Z]+$/");
            rules.Field(x => x.OptionalBio, "sometimes|min:5");
            rules.Each(x => x.Tags, "required|alpha");
            rules.Each(x => x.Items, item =>
            {
                item.Field(i => i.Sku, "required|max:20");
                item.Field(i => i.Quantity, [Rule.Min(1)]);
            });
            rules.Patch(x => x.Title, "required|max:100");
        }
    }

    private sealed record PairRequest(string First, string Second);

    private sealed class StopFirstFormValidator : Validator<PairRequest>
    {
        public StopFirstFormValidator()
        {
            StopOnFirstFailure = true;
        }

        protected override void Rules(RuleBuilder<PairRequest> rules)
        {
            rules.Field(x => x.First, "required|min:5");
            rules.Field(x => x.Second, "required");
        }
    }
}

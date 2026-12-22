using FluentValidation;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Tests.Support.Http;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class FormRequestLifecycleTests
{
    public FormRequestLifecycleTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task RequestValidatorBaseRunsLifecycleHooksInLaravelOrder()
    {
        var steps = new List<string>();
        var validator = new OrderLifecycleValidator(steps);
        var services = new ServiceCollection()
            .AddSingleton(MessageCatalog.Load(AppContext.BaseDirectory))
            .AddRequestValidator(validator)
            .AddScoped<IRequestValidator, RequestValidator>()
            .BuildServiceProvider();
        await using var lifetime = services.ConfigureAwait(false);
        var requestValidator = services.GetRequiredService<IRequestValidator>();
        var ct = TestContext.Current.CancellationToken;

        var valid = new ValidationLifecycleController.LifecycleOrderPayload { Authorized = true, Code = "  ab-12  " };
        var okErrors = await requestValidator.ValidateAsync(valid, ct);
        Assert.Empty(okErrors);
        Assert.Equal("AB-12", valid.Code);
        Assert.Equal(["authorize", "prepare", "after", "passed"], steps);

        steps.Clear();
        var afterInvalid = new ValidationLifecycleController.LifecycleOrderPayload { Authorized = true, Code = "BLOCKED" };
        var afterErrors = await requestValidator.ValidateAsync(afterInvalid, ct);
        Assert.Equal(["The code is blocked."], afterErrors["code"]);
        Assert.Equal(["authorize", "prepare", "after"], steps);

        steps.Clear();
        var denied = new ValidationLifecycleController.LifecycleOrderPayload { Authorized = false, Code = "OK" };
        var forbidden = await Assert.ThrowsAsync<HttpException>(() => requestValidator.ValidateAsync(denied, ct));
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.Status);
        Assert.Equal("Custom forbidden.", forbidden.UserMessage);
        Assert.Equal(["authorize"], steps);
    }

    [Fact]
    public async Task StopOnFirstFailureAndBailShortCircuitRemainingRules()
    {
        var stopValidator = new StopFirstValidator();
        var stopResult = await stopValidator.ValidateAsync(new PairPayload("", ""), TestContext.Current.CancellationToken);
        Assert.Single(stopResult.Errors);
        Assert.Equal("first", stopResult.Errors[0].PropertyName);

        var bailValidator = new InlineValidator<PairPayload>();
        bailValidator.RuleFor(x => x.First).Bail().NotEmpty().MinimumLength(5).Alpha();
        bailValidator.RuleFor(x => x.Second).NotEmpty();
        var bailResult = await bailValidator.ValidateAsync(new PairPayload("", ""), TestContext.Current.CancellationToken);
        Assert.Equal(2, bailResult.Errors.Count);
        Assert.Single(bailResult.Errors, e => e.PropertyName == "first");

        // RequestValidation honors StopOnFirstFailure before PatchNullScanner and AfterAsync.
        var afterCalls = 0;
        var patchStopValidator = new StopFirstPatchValidator(() => afterCalls++);
        var services = new ServiceCollection()
            .AddSingleton(MessageCatalog.Load(AppContext.BaseDirectory))
            .AddRequestValidator(patchStopValidator)
            .AddScoped<IRequestValidator, RequestValidator>()
            .BuildServiceProvider();
        await using var sp = services.ConfigureAwait(false);
        var reqValidator = services.GetRequiredService<IRequestValidator>();
        var ct = TestContext.Current.CancellationToken;

        var ruleFailErrors = await reqValidator.ValidateAsync(
            new StopPatchPayload("", PatchFields.Set<string>(null!), PatchFields.Set<string>(null!)), ct);
        Assert.Single(ruleFailErrors);
        Assert.True(ruleFailErrors.ContainsKey("name"));
        Assert.Equal(0, afterCalls);

        var patchFailErrors = await reqValidator.ValidateAsync(
            new StopPatchPayload("valid", PatchFields.Set<string>(null!), PatchFields.Set<string>(null!)), ct);
        Assert.Single(patchFailErrors);
        Assert.Equal(0, afterCalls);

        var cleanErrors = await reqValidator.ValidateAsync(
            new StopPatchPayload("valid", PatchFields.Set("a"), PatchFields.Set("b")), ct);
        Assert.Empty(cleanErrors);
        Assert.Equal(1, afterCalls);
    }

    [Fact]
    public async Task RuleForPatchSafelySkipsWhenNestedNullableParentIsNull()
    {
        var validator = new InlineValidator<NestedOwnerPayload>();
        validator.RuleForPatch(x => x.Profile!.Bio, rule => rule.NotEmpty().MaximumLength(10));

        var ct = TestContext.Current.CancellationToken;
        Assert.True((await validator.ValidateAsync(new NestedOwnerPayload(null), ct)).IsValid);
        Assert.True((await validator.ValidateAsync(new NestedOwnerPayload(new NestedProfile(default)), ct)).IsValid);
        Assert.True((await validator.ValidateAsync(new NestedOwnerPayload(new NestedProfile(PatchFields.Set("short"))), ct)).IsValid);
        Assert.False((await validator.ValidateAsync(new NestedOwnerPayload(new NestedProfile(PatchFields.Set("way too long bio"))), ct)).IsValid);
    }

    [Fact]
    public async Task MvcControllerRunsFormRequestAuthorizationAndPassedValidation()
    {
        var trace = new List<string>();
        var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(ValidationLifecycleController))(services);
                services.AddSingleton<ICollection<string>>(trace);
                services.AddTransient(_ => new ValidationLifecycleController(trace));
                services.AddRequestValidator<ValidationLifecycleController.LifecycleOrderPayload>(new OrderLifecycleValidator(trace));
            },
        });
        await using var lifetime = app.ConfigureAwait(false);
        using var client = await app.StartClientAsync();

        using var denied = await client.SendJsonAsync(HttpMethod.Post, "/v1/lifecycle-test", """{"authorized":false,"code":"ok"}""");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        trace.Clear();
        using var allowed = await client.SendJsonAsync(HttpMethod.Post, "/v1/lifecycle-test", """{"authorized":true,"code":"  ok  "}""");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        var json = await TestApi.ReadAsync(allowed);
        Assert.Equal("OK", json["code"]?.GetValue<string>());
        Assert.Equal(["authorize", "prepare", "after", "passed", "action"], trace);
    }

    private sealed class OrderLifecycleValidator : RequestValidatorBase<ValidationLifecycleController.LifecycleOrderPayload>
    {
        private readonly List<string> steps;

        public OrderLifecycleValidator()
            : this([])
        {
        }

        public OrderLifecycleValidator(List<string> steps)
        {
            this.steps = steps;
            RuleFor(x => x.Code).NotEmpty().MaximumLength(20);
        }

        protected override string AuthorizationFailureMessage => "Custom forbidden.";

        protected override ValueTask<bool> AuthorizeAsync(
            ValidationLifecycleController.LifecycleOrderPayload value,
            HttpContext? httpContext,
            CancellationToken cancellationToken)
        {
            steps.Add("authorize");
            return ValueTask.FromResult(value.Authorized);
        }

        protected override ValueTask PrepareAsync(ValidationLifecycleController.LifecycleOrderPayload value, CancellationToken cancellationToken)
        {
            steps.Add("prepare");
            value.Code = value.Code.Trim().ToUpperInvariant();
            return ValueTask.CompletedTask;
        }

        protected override ValueTask AfterAsync(
            ValidationLifecycleController.LifecycleOrderPayload value,
            ValidationErrors errors,
            CancellationToken cancellationToken)
        {
            steps.Add("after");
            if (!errors.Any && value.Code == "BLOCKED")
            {
                errors.Add("code", "The code is blocked.");
                Assert.Equal(1, errors.Count);
            }

            return ValueTask.CompletedTask;
        }

        protected override ValueTask PassedValidationAsync(
            ValidationLifecycleController.LifecycleOrderPayload value,
            HttpContext? httpContext,
            CancellationToken cancellationToken)
        {
            steps.Add("passed");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StopFirstValidator : RequestValidatorBase<PairPayload>
    {
        public StopFirstValidator()
        {
            StopOnFirstFailure = true;
            Assert.True(StopOnFirstFailure);
            RuleFor(x => x.First).NotEmpty().MinimumLength(5);
            RuleFor(x => x.Second).NotEmpty();
        }
    }

    private sealed record PairPayload(string First, string Second);

    private sealed record StopPatchPayload(string Name, PatchField<string> First, PatchField<string> Second);

    private sealed class StopFirstPatchValidator : RequestValidatorBase<StopPatchPayload>
    {
        private readonly Action onAfter;

        public StopFirstPatchValidator()
            : this(static () => { })
        {
        }

        public StopFirstPatchValidator(Action onAfter)
        {
            this.onAfter = onAfter;
            StopOnFirstFailure = true;
            RuleFor(x => x.Name).NotEmpty();
        }

        protected override ValueTask AfterAsync(StopPatchPayload value, ValidationErrors errors, CancellationToken cancellationToken)
        {
            onAfter();
            return ValueTask.CompletedTask;
        }
    }

    private sealed record NestedProfile(PatchField<string> Bio);

    private sealed record NestedOwnerPayload(NestedProfile? Profile);
}

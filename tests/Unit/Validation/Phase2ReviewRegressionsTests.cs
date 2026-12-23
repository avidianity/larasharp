using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class Phase2ReviewRegressionsTests
{
    private static readonly string[] SampleEmails = ["a@b.com", "c@d.com"];
    private static readonly string[] SingleItem = ["x"];

    public Phase2ReviewRegressionsTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task H1AndH2AndH3DatabaseRuleEdgeCases()
    {
        var ct = TestContext.Current.CancellationToken;
        var seen = new List<DatabaseRuleQuery>();
        var checker = new StubDbChecker(q => { seen.Add(q); return false; });
        await using var sp = BuildProvider(s => s.AddSingleton<IDatabaseRuleChecker>(checker));

        // H2: wildcard & ForEach infer "emails" instead of "0"
        var dyn = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["emails"] = SampleEmails },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["emails.*"] = "unique:users" },
            services: sp).CheckAsync(ct);
        Assert.False(dyn.Fails);
        Assert.All(seen, static q => Assert.Equal("emails", q.Column));

        // H3: extra conditions parsed & odd trailing arg throws
        seen.Clear();
        _ = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["email"] = "a@b.com" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
            {
                ["email"] = "exists:users,email,tenant_id,10,role,!guest,deleted_at,NULL,verified_at,NOT_NULL",
            },
            services: sp).CheckAsync(ct);
        var clauses = Assert.Single(seen).Clauses!;
        Assert.Equal(4, clauses.Count);
        Assert.Equal(DatabaseRuleClauseKind.Equals, clauses[0].Kind);
        Assert.Equal(DatabaseRuleClauseKind.NotEquals, clauses[1].Kind);
        Assert.Equal("guest", clauses[1].Value);
        Assert.Equal(DatabaseRuleClauseKind.IsNull, clauses[2].Kind);
        Assert.Equal(DatabaseRuleClauseKind.IsNotNull, clauses[3].Kind);

        await Assert.ThrowsAsync<ArgumentException>(() => DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "1" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["id"] = "exists:orders,id,tenant_id" },
            services: sp).CheckAsync(ct));

        // H1: skip DB query after prior failure, reject NUL & non-scalar without querying
        seen.Clear();
        var skipped = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "not-a-uuid",
                ["nul"] = "a\0b",
                ["arr"] = SingleItem,
            },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
            {
                ["id"] = "uuid|exists:users,id",
                ["nul"] = "exists:users,email",
                ["arr"] = "exists:users,email",
            },
            services: sp).CheckAsync(ct);
        Assert.Equal(3, skipped.Errors.Count);
        Assert.Empty(seen);
    }

    [Fact]
    public async Task M1HibpFailOpenAndSkipUncompromisedAfterPasswordFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        using var outageHandler = new StubHttpHandler(_ => throw new HttpRequestException("down"));
        using var outageClient = new HttpClient(outageHandler);
        using var outageHibp = new HibpPasswordBreachChecker(outageClient);
        Assert.Equal(0, await outageHibp.CountBreachesAsync("hunter2", ct));

        using var timeoutHandler = new StubHttpHandler(_ => throw new TaskCanceledException("timeout"));
        using var timeoutClient = new HttpClient(timeoutHandler);
        using var timeoutHibp = new HibpPasswordBreachChecker(timeoutClient);
        Assert.Equal(0, await timeoutHibp.CountBreachesAsync("hunter2", ct));

        Assert.Equal(0, HibpPasswordBreachChecker.ParseCount("D66A63D4BF1747940578EC3D0103530E21D:notanumber\n", "D66A63D4BF1747940578EC3D0103530E21D"));

        var calls = 0;
        await using var sp = BuildProvider(s =>
        {
            s.AddSingleton<IPasswordBreachChecker>(new StubBreachChecker(_ => { calls++; return 99; }));
            s.AddRequestValidator<ShortPwdPayload>(new ShortPwdValidator());
        });
        var errors = await sp.GetRequiredService<IRequestValidator>().ValidateAsync(new ShortPwdPayload("abc"), ct);
        Assert.True(errors.ContainsKey("password"));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task M2AndM3DnsAndEmailHardening()
    {
        var ct = TestContext.Current.CancellationToken;
        var dns = new SystemDnsRecordChecker();
        Assert.False(await dns.HasValidMailHostAsync("127.0.0.1", ct));
        Assert.False(await dns.HasValidMailHostAsync("::1", ct));
        Assert.False(await dns.HasValidMailHostAsync("localhost", ct));
        Assert.False(await dns.HasValidMailHostAsync("intranet", ct));
        Assert.False(await dns.HasValidMailHostAsync("bad_domain..com", ct));

        var badEmails = new[]
        {
            "a<b>@x.com",
            "a@x_!.com",
            ".a@x.com",
            "a.@x.com",
            "a..b@x.com",
            "a@.x.com",
            "a@x..com",
            new string('a', 65) + "@example.com",
            new string('a', 60) + "@" + new string('b', 60) + "." + new string('c', 60) + "." + new string('d', 60) + "." + new string('e', 20) + ".com",
        };
        foreach (var bad in badEmails)
        {
            var res = await DynamicValidator.Make(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["e"] = bad },
                new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["e"] = "email:rfc" }).CheckAsync(ct);
            Assert.True(res.Fails, $"Expected '{bad}' to fail email validation.");
        }
    }

    [Fact]
    public async Task M4M5M6M7DynamicScopeAnyOfKeysNestedExcludeAndFileAccessor()
    {
        var ct = TestContext.Current.CancellationToken;

        // M4: nested DynamicValidator without explicit services preserves ambient services
        var seen = new List<DatabaseRuleQuery>();
        await using var sp = BuildProvider(s => s.AddSingleton<IDatabaseRuleChecker>(new StubDbChecker(q => { seen.Add(q); return true; })));
        using (ValidationSetup.UseServices(sp))
        {
            var nested = await DynamicValidator.Make(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["email"] = "a@b.com" },
                new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["email"] = "exists:users,email" }).CheckAsync(ct);
            Assert.False(nested.Fails);
            Assert.Single(seen);
        }

        // M5: Each + AnyOf([ForEach]) & nested AnyOf land errors on items[0].1 (normalized to items.0.1 by IRequestValidator)
        var matrixValidator = new MatrixValidator();
        var rawFv = await ((FluentValidation.IValidator<MatrixPayload>)matrixValidator).ValidateAsync(new MatrixPayload([["1", "bad"]]), ct);
        Assert.Equal("items[0].1", Assert.Single(rawFv.Errors).PropertyName);
        Assert.DoesNotContain("value.1", rawFv.Errors[0].ErrorMessage, StringComparison.Ordinal);

        await using var sp5 = BuildProvider(s => s.AddRequestValidator<MatrixPayload>(matrixValidator));
        var errs = await sp5.GetRequiredService<IRequestValidator>().ValidateAsync(new MatrixPayload([["1", "bad"]]), ct);
        Assert.True(errs.ContainsKey("items.0.1"));
        Assert.DoesNotContain("value.1", errs["items.0.1"][0], StringComparison.Ordinal);

        // M6: nested ForEach exclude_if filters Validated() recursively
        var m6 = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["flag"] = 1, ["m"] = new[] { SingleItem } },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
            {
                ["flag"] = "integer",
                ["m"] = [Rule.ForEach(Rule.ForEach("exclude_if:flag,1"))],
            }).CheckAsync(ct);
        Assert.False(m6.Fails);
        var outer = Assert.IsType<List<object?>>(m6.Validated()["m"]);
        var inner = Assert.IsType<List<object?>>(Assert.Single(outer));
        Assert.Empty(inner);

        // M7: prohibited_if:name,bob on IFormFile items reads root name, not IFormFile.Name
        var file = new FormFile(new MemoryStream("ok"u8.ToArray()), 0, 2, "file", "a.txt");
        var m7 = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "bob", ["files"] = new[] { file } },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["files"] = [Rule.ForEach("prohibited_if:name,bob")] }).CheckAsync(ct);
        Assert.True(m7.Fails);
        Assert.True(m7.Errors.ContainsKey("files.0"));
    }

    [Fact]
    public async Task M8PreflightM9StreamingEncodingAndLowFixes()
    {
        var ct = TestContext.Current.CancellationToken;

        // M8: Preflight fails fast when IDatabaseRuleChecker or ICurrentPasswordVerifier is missing
        _ = new DbOnlyPayload("a@b.com");
        _ = new PwdOnlyPayload("secret");
        await using var missingDb = BuildProvider(s => s.AddRequestValidator<DbOnlyPayload>(
            new RuleActionValidator<DbOnlyPayload>(r => r.Field(x => x.AccountEmail, [Rule.Unique("users")]))));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            missingDb.GetRequiredService<IPreflightCheck>().CheckAsync(missingDb, ct));

        await using var missingPwd = BuildProvider(s => s.AddRequestValidator<PwdOnlyPayload>(
            new RuleActionValidator<PwdOnlyPayload>(r => r.Field(x => x.CurrentSecret, [Rule.CurrentPassword()]))));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            missingPwd.GetRequiredService<IPreflightCheck>().CheckAsync(missingPwd, ct));

        // M9: EncodingValidator decodes >16KB multi-byte UTF-8 across chunk boundary & skips on prior failure
        var prefix = new string('a', (16 * 1024) - 1);
        var bytes = Encoding.UTF8.GetBytes(prefix + "€" + "tail");
        var largeValid = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "big.txt");
        var resValid = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["f"] = largeValid },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["f"] = [Rule.File().Encoding("utf-8")] }).CheckAsync(ct);
        Assert.False(resValid.Fails);

        // Low: StopOnFirstFailure propagates into ForEach & dynamic bail predicate runs once
        var bailCalls = 0;
        await using var spLow = BuildProvider(s =>
        {
            s.AddRequestValidator<StopPayload>(new StopForEachValidator());
            s.AddRequestValidator<BailOncePayload>(new BailOnceValidator(() => { bailCalls++; return true; }));
        });
        var runner = spLow.GetRequiredService<IRequestValidator>();
        var stopErrors = await runner.ValidateAsync(new StopPayload(["bad1", "bad2"]), ct);
        Assert.Single(stopErrors);
        _ = await runner.ValidateAsync(new BailOncePayload("x"), ct);
        Assert.Equal(1, bailCalls);
    }

    private static ServiceProvider BuildProvider(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        new ValidationServiceProvider().Register(services);
        configure(services);
        return services.BuildServiceProvider();
    }

    private sealed class StubDbChecker(Func<DatabaseRuleQuery, bool> fn) : IDatabaseRuleChecker
    {
        public ValueTask<bool> ExistsAsync(DatabaseRuleQuery query, CancellationToken cancellationToken = default) => ValueTask.FromResult(fn(query));
    }

    private sealed class StubBreachChecker(Func<string, int> fn) : IPasswordBreachChecker
    {
        public ValueTask<int> CountBreachesAsync(string password, CancellationToken cancellationToken = default) => ValueTask.FromResult(fn(password));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(fn(request));
    }

    private sealed record ShortPwdPayload(string Password);

    private sealed class ShortPwdValidator : Validator<ShortPwdPayload>
    {
        protected override void Rules(RuleBuilder<ShortPwdPayload> rules) =>
            rules.Field(x => x.Password, [Rule.Password().Min(8).Uncompromised()]);
    }

    private sealed record MatrixPayload(List<List<string>> Items);

    private sealed class MatrixValidator : Validator<MatrixPayload>
    {
        protected override void Rules(RuleBuilder<MatrixPayload> rules) =>
            rules.Each(x => x.Items, [Rule.AnyOf([Rule.ForEach("integer")], "string")]);
    }

    private sealed record DbOnlyPayload(string AccountEmail);

    private sealed record PwdOnlyPayload(string CurrentSecret);

    private sealed class RuleActionValidator<T>(Action<RuleBuilder<T>> configure) : Validator<T>
        where T : notnull
    {
        protected override void Rules(RuleBuilder<T> rules) => configure(rules);
    }

    private sealed record StopPayload(List<string> Items);

    private sealed class StopForEachValidator : Validator<StopPayload>
    {
        public StopForEachValidator() => StopOnFirstFailure = true;

        protected override void Rules(RuleBuilder<StopPayload> rules) =>
            rules.Field(x => x.Items, [Rule.ForEach("integer")]);
    }

    private sealed record BailOncePayload(string Value);

    private sealed class BailOnceValidator(Func<bool> predicate) : Validator<BailOncePayload>
    {
        protected override void Rules(RuleBuilder<BailOncePayload> rules) =>
            rules.Field(x => x.Value, [Rule.When(predicate, "bail"), "min:5", "email"]);
    }
}

using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using System.Net;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class Phase2ValidationRulesTests
{
    public Phase2ValidationRulesTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task ExistsAndUniqueWorkInTypedAndDynamicValidatorsViaScopedServices()
    {
        var ct = TestContext.Current.CancellationToken;
        var seenQueries = new List<DatabaseRuleQuery>();
        var checker = new StubDatabaseChecker(q =>
        {
            seenQueries.Add(q);
            return q.Table == "organizations" && Equals(q.Value, 42)
                || (q.Table == "users" && Equals(q.Value, "taken@example.com") && !Equals(q.IgnoreValue, "7"));
        });

        await using var sp = CreateProvider(s => s.AddSingleton<IDatabaseRuleChecker>(checker), new AccountValidator());
        await AssertValidAndFailedKeysAsync(
            sp,
            new AccountPayload(42, "free@example.com", "taken@example.com"),
            new AccountPayload(99, "taken@example.com", "taken@example.com"),
            ["email", "organization_id"],
            ct);

        var dyn = await CheckDynamicAsync(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["email"] = "taken@example.com", ["org"] = 42 },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["email"] = "unique:users", ["org"] = "exists:organizations,id" },
            sp, ct);
        Assert.Equal(["email"], [.. dyn.Errors.Keys]);
        Assert.Contains(seenQueries, static q => q.Table == "users" && q.Column == "email");
    }

    [Fact]
    public async Task CurrentPasswordVerifiesGuardInTypedAndDynamicValidators()
    {
        var ct = TestContext.Current.CancellationToken;
        var verifier = new StubPasswordVerifier((pwd, guard) => pwd == "secret" && guard == "api");
        await using var sp = CreateProvider(s => s.AddSingleton<ICurrentPasswordVerifier>(verifier), new CurrentPasswordValidator());
        var runner = sp.GetRequiredService<IRequestValidator>();

        Assert.Empty(await runner.ValidateAsync(new CurrentPasswordPayload("secret"), ct));
        Assert.Equal(["The password is incorrect."], (await runner.ValidateAsync(new CurrentPasswordPayload("wrong"), ct))["password"]);

        var dyn = await CheckDynamicAsync(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["password"] = "wrong" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["password"] = "current_password:api" },
            sp, ct);
        Assert.Equal(["password"], [.. dyn.Errors.Keys]);
    }

    [Fact]
    public async Task PasswordUncompromisedChecksThresholdAndHibpRangeParsing()
    {
        var ct = TestContext.Current.CancellationToken;
        var breachChecker = new StubBreachChecker(pwd => pwd == "P@ssw0rd123" ? 5 : 0);
        await using var sp = CreateProvider(s => s.AddSingleton<IPasswordBreachChecker>(breachChecker), new UncompromisedPasswordValidator());
        await AssertValidAndFailedKeysAsync(
            sp,
            new PasswordPayload("Unique!Pass99"),
            new PasswordPayload("P@ssw0rd123"),
            ["password"],
            ct);

        const string hunter2Suffix = "D66A63D4BF1747940578EC3D0103530E21D";
        using var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"00000000000000000000000000000000000:0\n{hunter2Suffix}:42\n"),
        });
        using var httpClient = new HttpClient(handler);
        using var hibp = new HibpPasswordBreachChecker(httpClient);
        Assert.Equal(42, await hibp.CountBreachesAsync("hunter2", ct));
        Assert.Equal(0, await hibp.CountBreachesAsync("not-present-secret", ct));

        using var failingHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var failingClient = new HttpClient(failingHandler);
        using var failingHibp = new HibpPasswordBreachChecker(failingClient);
        Assert.Equal(0, await failingHibp.CountBreachesAsync("hunter2", ct));
    }

    [Fact]
    public async Task EncodingValidatesStringsAndUploadedFilesStrictly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var sp = CreateProvider(static _ => { }, new EncodingPayloadValidator());
        var validFile = CreateFormFile("ok.txt", Encoding.UTF8.GetBytes("hello café"));
        var invalidUtf8File = CreateFormFile("bad.txt", [0xFF, 0xFE, 0x80]);

        await AssertValidAndFailedKeysAsync(
            sp,
            new EncodingPayload("hello", validFile),
            new EncodingPayload("café", invalidUtf8File),
            ["ascii_text", "utf8_file"],
            ct);

        var dyn = await CheckDynamicAsync(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["note"] = "café" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["note"] = "encoding:ascii" },
            services: null, ct);
        Assert.Equal(["note"], [.. dyn.Errors.Keys]);
    }

    [Fact]
    public async Task EmailModesSupportDnsSpoofAndFilterUnicode()
    {
        var ct = TestContext.Current.CancellationToken;
        var dns = new StubDnsChecker(domain => domain.Equals("valid.example", StringComparison.OrdinalIgnoreCase));
        await using var sp = CreateProvider(s => s.AddSingleton<IDnsRecordChecker>(dns), new EmailModesValidator());
        await AssertValidAndFailedKeysAsync(
            sp,
            new EmailModesPayload("user@valid.example", "alice@example.com", "üser@exämple.de"),
            new EmailModesPayload("user@invalid.example", "аlice@example.com", "bad\u0007@example.com"),
            ["dns_email", "spoof_email", "unicode_email"],
            ct);

        var bidi = await CheckDynamicAsync(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["email"] = "a\u202Eb@example.com" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["email"] = "email:spoof" },
            services: null, ct);
        Assert.True(bidi.Fails);
    }

    [Fact]
    public async Task PreflightCheckPassesForValidatorUsingAllPhase2Rules()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var sp = CreateProvider(s =>
        {
            s.AddSingleton<IDatabaseRuleChecker>(new StubDatabaseChecker(static _ => true));
            s.AddSingleton<ICurrentPasswordVerifier>(new StubPasswordVerifier(static (_, _) => true));
        }, new Phase2PreflightValidator());
        _ = new PreflightPayload("a@b.c", "Abcdef1!", "secret", "ok", CreateFormFile("p.txt", [65]));

        foreach (var check in sp.GetServices<IPreflightCheck>())
        {
            await check.CheckAsync(sp, ct);
        }
    }

    private static async Task AssertValidAndFailedKeysAsync<TPayload>(
        IServiceProvider sp,
        TPayload valid,
        TPayload invalid,
        string[] expectedFailedKeys,
        CancellationToken ct)
        where TPayload : notnull
    {
        var runner = sp.GetRequiredService<IRequestValidator>();
        Assert.Empty(await runner.ValidateAsync(valid, ct).ConfigureAwait(false));
        var failed = await runner.ValidateAsync(invalid, ct).ConfigureAwait(false);
        Assert.Equal<string>(expectedFailedKeys, failed.Keys.OrderBy(static k => k, StringComparer.Ordinal));
    }

    private static ServiceProvider CreateProvider<TPayload>(Action<IServiceCollection> configure, Validator<TPayload> validator)
        where TPayload : notnull
    {
        var services = new ServiceCollection();
        new ValidationServiceProvider().Register(services);
        configure(services);
        services.AddRequestValidator(validator);
        return services.BuildServiceProvider();
    }

    private static Task<ValidationResult> CheckDynamicAsync(
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyDictionary<string, RuleSpec> rules,
        IServiceProvider? services,
        CancellationToken ct) =>
        DynamicValidator.Make(data, rules, services: services).CheckAsync(ct);

    private static FormFile CreateFormFile(string fileName, byte[] bytes) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "file", fileName);

    private sealed class StubDatabaseChecker(Func<DatabaseRuleQuery, bool> predicate) : IDatabaseRuleChecker
    {
        public ValueTask<bool> ExistsAsync(DatabaseRuleQuery query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(predicate(query));
    }

    private sealed class StubPasswordVerifier(Func<string, string?, bool> predicate) : ICurrentPasswordVerifier
    {
        public ValueTask<bool> VerifyAsync(string password, string? guard, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(predicate(password, guard));
    }

    private sealed class StubBreachChecker(Func<string, int> counter) : IPasswordBreachChecker
    {
        public ValueTask<int> CountBreachesAsync(string password, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(counter(password));
    }

    private sealed class StubDnsChecker(Func<string, bool> predicate) : IDnsRecordChecker
    {
        public ValueTask<bool> HasValidMailHostAsync(string domain, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(predicate(domain));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed record AccountPayload(int OrganizationId, string Email, string UpdateEmail);

    private sealed class AccountValidator : Validator<AccountPayload>
    {
        protected override void Rules(RuleBuilder<AccountPayload> rules) =>
            rules.Field(x => x.OrganizationId, [Rule.Exists("organizations", "id")])
                .Field(x => x.Email, [Rule.Unique("users")])
                .Field(x => x.UpdateEmail, "unique:users,email,7,id");
    }

    private sealed record CurrentPasswordPayload(string Password);

    private sealed class CurrentPasswordValidator : Validator<CurrentPasswordPayload>
    {
        protected override void Rules(RuleBuilder<CurrentPasswordPayload> rules) =>
            rules.Field(x => x.Password, [Rule.CurrentPassword("api")]);
    }

    private sealed record PasswordPayload(string Password);

    private sealed class UncompromisedPasswordValidator : Validator<PasswordPayload>
    {
        protected override void Rules(RuleBuilder<PasswordPayload> rules) =>
            rules.Field(x => x.Password, [Rule.Password().Min(8).Uncompromised(2)]);
    }

    private sealed record EncodingPayload(string AsciiText, IFormFile Utf8File);

    private sealed class EncodingPayloadValidator : Validator<EncodingPayload>
    {
        protected override void Rules(RuleBuilder<EncodingPayload> rules) =>
            rules.Field(x => x.AsciiText, [Rule.Encoding("ascii")])
                .Field(x => x.Utf8File, [Rule.File().Encoding("utf-8")]);
    }

    private sealed record EmailModesPayload(string DnsEmail, string SpoofEmail, string UnicodeEmail);

    private sealed class EmailModesValidator : Validator<EmailModesPayload>
    {
        protected override void Rules(RuleBuilder<EmailModesPayload> rules) =>
            rules.Field(x => x.DnsEmail, [Rule.Email().ValidateMxRecord()])
                .Field(x => x.SpoofEmail, [Rule.Email().PreventSpoofing()])
                .Field(x => x.UnicodeEmail, [Rule.Email().FilterUnicode()]);
    }

    private sealed record PreflightPayload(string Email, string Password, string Current, string Note, IFormFile File);

    private sealed class Phase2PreflightValidator : Validator<PreflightPayload>
    {
        protected override void Rules(RuleBuilder<PreflightPayload> rules) =>
            rules.Field(x => x.Email, [Rule.Email().ValidateMxRecord().PreventSpoofing(), Rule.Unique("users"), Rule.Exists("users", "email")])
                .Field(x => x.Password, [Rule.Password().Min(8).Uncompromised()])
                .Field(x => x.Current, [Rule.CurrentPassword()])
                .Field(x => x.Note, [Rule.Encoding("utf-8")])
                .Field(x => x.File, [Rule.File().Encoding("utf-8")]);
    }
}

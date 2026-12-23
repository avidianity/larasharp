using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class Phase2FinalRegressionsTests
{
    public Phase2FinalRegressionsTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public async Task PreflightDetectsMissingServicesNestedInsideEachForEachAndAnyOf()
    {
        var ct = TestContext.Current.CancellationToken;
        _ = new ListPayload(["a@b.com"]);
        _ = new ContactPayload("a@b.com");
        _ = new ContactsPayload([new ContactPayload("a@b.com")]);
        _ = new EmailPayload("a@b.com");

        await AssertPreflightFailsAsync<ListPayload>(
            r => r.Each(x => x.Emails, "unique:users,email"), ct);
        await AssertPreflightFailsAsync<ContactsPayload>(
            r => r.Each(x => x.Contacts, item => item.Field(c => c.Email, "unique:users,email")), ct);
        await AssertPreflightFailsAsync<ListPayload>(
            r => r.Field(x => x.Emails, [Rule.ForEach("unique:users,email")]), ct);
        await AssertPreflightFailsAsync<EmailPayload>(
            r => r.Field(x => x.Email, [Rule.AnyOf("unique:users,email", "email")]), ct);
        await AssertPreflightFailsAsync<ListPayload>(
            r => r.Field(x => x.Emails, [Rule.ForEach(Rule.AnyOf("exists:users,email", "email"))]), ct);
        await AssertPreflightFailsAsync<ListPayload>(
            r => r.Field(x => x.Emails, [Rule.ForEach(Rule.When(() => true, "current_password"))]), ct);
    }

    [Theory]
    [InlineData("email", true)]
    [InlineData("email:rfc", true)]
    [InlineData("email:rfc,strict", true)]
    [InlineData("email:filter_unicode", true)]
    [InlineData("email:filter", false)]
    public async Task InternationalizedDomainsPassDefaultRfcStrictAndFilterUnicodeModes(string rule, bool expectedPass)
    {
        var ct = TestContext.Current.CancellationToken;
        var result = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["email"] = "user@münchen.de" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["email"] = rule }).CheckAsync(ct);
        Assert.Equal(!expectedPass, result.Fails);
    }

    [Fact]
    public async Task ImageAllowSvgStringOptionAcceptsSvgUploads()
    {
        var ct = TestContext.Current.CancellationToken;
        var svgBytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");
        using var stream = new MemoryStream(svgBytes);
        var file = new FormFile(stream, 0, svgBytes.Length, "avatar", "logo.svg");

        var blocked = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["avatar"] = file },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["avatar"] = "image" }).CheckAsync(ct);
        Assert.True(blocked.Fails);

        stream.Position = 0;
        var allowed = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["avatar"] = file },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["avatar"] = "image:allow_svg" }).CheckAsync(ct);
        Assert.True(allowed.IsValid);
    }

    private static async Task AssertPreflightFailsAsync<T>(Action<RuleBuilder<T>> configure, CancellationToken ct)
        where T : notnull
    {
        var services = new ServiceCollection();
        new ValidationServiceProvider().Register(services);
        services.AddRequestValidator<T>(new InlineRuleValidator<T>(configure));
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.GetRequiredService<IPreflightCheck>().CheckAsync(provider, ct)).ConfigureAwait(true);
    }

    private sealed record ListPayload(List<string> Emails);

    private sealed record ContactPayload(string Email);

    private sealed record ContactsPayload(List<ContactPayload> Contacts);

    private sealed record EmailPayload(string Email);

    private sealed class InlineRuleValidator<T>(Action<RuleBuilder<T>> configure) : Validator<T>
        where T : notnull
    {
        protected override void Rules(RuleBuilder<T> rules) => configure(rules);
    }
}

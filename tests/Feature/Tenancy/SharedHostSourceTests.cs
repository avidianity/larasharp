using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using System.Text.Json;
using Xunit;
using static Larasharp.Tests.Feature.Tenancy.SharedHostApp;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Finds the tenant of a request to a host that all tenants share.</summary>
public sealed class SharedHostSourceTests
{
    private const string A = "aa.example.com";
    private const string B = "bb.example.com";
    private const string SecondHost = "api2.example.com";
    private const string FormerlyOwned = "old.example.com";

    [Fact]
    public async Task EverySourceNamesTheTenant()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        foreach (var (code, host) in ((string, string)[])[("aa", A), ("bb", B)])
        {
            var token = Bearer(await app.IssueAsync(host));
            foreach (var source in ((string, string)[])[token, Origin(host), ("Origin", $"http://{host}:8080"), Code(code)])
                Assert.Equal($"{code}:{code}", await app.GetAsync("/tenant", source));
            Assert.Equal("7", await app.GetAsync("/credentials/user", token, Origin(host), Code(code)));
            Assert.Equal("7", await app.GetAsync("/credentials/user", token, Origin("unknown.example.com")));
            Assert.Equal("7", await app.GetAsync("/credentials/user", token, ("Origin", "null")));
        }
    }

    [Fact]
    public async Task SourcesOfDifferentTenantsAreRefused()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var token = Bearer(await app.IssueAsync(A));
        Assert.Equal("400", await app.GetAsync("/tenant", token, Origin(B)));
        Assert.Equal("400", await app.GetAsync("/tenant", token, Code("bb")));
        Assert.Equal("400", await app.GetAsync("/tenant", Origin(A), Code("bb")));
        Assert.Equal("400", await app.GetAsync("/tenant", Code("aa, bb")));
        Assert.Equal("404", await app.GetAsync("/tenant", token, Code("cc")));
    }

    [Fact]
    public async Task RequestWithoutASourceLearnsWhatIsMissing()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        foreach (var headers in ((string, string)[][])[[], [Origin("unknown.example.com")], [("Origin", "null")], [Origin(Host)], [Origin("admin.example.com")]])
        {
            var (status, body, _) = await app.SendAsync("GET", "/tenant", headers);
            Assert.Equal(400, status);
            Assert.Equal("tenant_required", Json(body, "code"));
            Assert.Equal(
                "This address serves all tenants, and the request names none. Send an access token, call from a page on a hostname of the tenant, "
                    + "or send the code of the tenant in the header 'X-Customer'.",
                Json(body, "message"));
        }

        Assert.Equal("400", await app.GetAsync("/unknown"));
    }

    [Fact]
    public async Task MessageNamesNoHeaderWhenNoneIsConfigured()
    {
        var app = await StartAsync(header: string.Empty);
        await using var appLifetime = app.ConfigureAwait(true);
        var (status, body, _) = await app.SendAsync("GET", "/tenant", Code("aa"));
        Assert.Equal(400, status);
        Assert.EndsWith("call from a page on a hostname of the tenant.", Json(body, "message"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnusableTokenGetsTheAnswerOfAGuard()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var valid = await app.IssueAsync(A);
        var parts = valid.Split('.');
        var forged = $"{parts[0]}.{parts[1]}.{new string('A', parts[2].Length)}";
        var central = await app.IssueAsync("admin.example.com");
        foreach (var token in (string[])[forged, central, "7"])
        {
            var (status, body, response) = await app.SendAsync("GET", "/tenant", Bearer(token));
            Assert.Equal((401, "Bearer"), (status, response.Headers.WwwAuthenticate.ToString()));
            Assert.Equal(("unauthenticated", "Unauthenticated."), (Json(body, "code"), Json(body, "message")));

            // Another source runs the request in its tenant, where the guard refuses the token.
            Assert.Equal("none", await app.GetAsync("/credentials/user", Bearer(token), Origin(A)));
            Assert.Equal("none", await app.GetAsync("/credentials/user", Bearer(token), Code("bb")));
        }
    }

    [Fact]
    public async Task ValidTokenOfAnUnknownTenantFindsNothing()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var other = await StartAsync();
        await using var otherLifetime = other.ConfigureAwait(true);
        Assert.Equal("404", await app.GetAsync("/tenant", Bearer(await other.IssueAsync(A))));
    }

    [Fact]
    public async Task StatusOfTheTenantCountsAsOnItsHostname()
    {
        var gate = new TenantGateModule();
        var app = await StartAsync(modules: gate);
        await using var appLifetime = app.ConfigureAwait(true);
        var services = app.Web.Web.Services;
        var token = Bearer(await app.IssueAsync(A));
        await gate.OpenAsync(services, "aa", "bb");
        Assert.Equal("aa:aa", await app.GetAsync("/tenant", token));

        await gate.HoldAsync(services, "aa");
        Assert.Equal("503", await app.GetAsync("/tenant", token));
        Assert.Equal("bb:bb", await app.GetAsync("/tenant", Code("bb")));
        await gate.OpenAsync(services, "aa");

        await app.Workspace.RunAsync("tenant:pause", "aa");
        foreach (var source in ((string, string)[])[token, Origin(A), Code("aa")])
        {
            var (status, _, response) = await app.SendAsync("GET", "/tenant", source);
            Assert.Equal((503, 30d), (status, response.Headers.RetryAfter!.Delta!.Value.TotalSeconds));
        }

        await app.Workspace.RunAsync("tenant:close", "aa");
        foreach (var source in ((string, string)[])[token, Code("aa")])
            Assert.Equal("404", await app.GetAsync("/tenant", source));
    }

    [Fact]
    public async Task OriginOfAClosedTenantLooksUnknown()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:close", "aa");
        foreach (var headers in ((string, string)[][])[[], [Bearer("7")], [Code("bb")]])
        {
            var unknown = await app.SendAsync("GET", "/tenant", [Origin("unknown.example.com"), .. headers]);
            var closed = await app.SendAsync("GET", "/tenant", [Origin(A), .. headers]);
            Assert.Equal(unknown.Status, closed.Status);
            if (unknown.Status != 200)
                Assert.Equal((Json(unknown.Body, "code"), Json(unknown.Body, "message")), (Json(closed.Body, "code"), Json(closed.Body, "message")));
        }
    }

    [Theory]
    [InlineData("alias.example.com")]
    [InlineData("127.0.0.1")]
    public async Task HeaderSelectsNothingOnAHostThatIsNotListed(string host)
    {
        var app = await StartAsync(static services => services.AddResponseCaching(), static pipeline =>
        {
            pipeline.UseTenancy();
            pipeline.UseResponseCaching();
        });
        await using var appLifetime = app.ConfigureAwait(true);
        foreach (var header in ((string, string)[])[Code("aa"), Code("bb"), Code("zz"), Code("aa, bb")])
            Assert.Equal("404", await app.Web.GetAsync(host, "/shared/response-cache", header));
        Assert.StartsWith("aa:", await app.Web.GetAsync(A, "/shared/response-cache", Code("aa")), StringComparison.Ordinal);
        Assert.Equal("400", await app.Web.GetAsync(A, "/shared/response-cache", Code("bb")));
    }

    [Fact]
    public async Task CentralAndHealthRoutesStayAsTheyAre()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        Assert.Equal("404", await app.GetAsync("/central", Code("aa")));
        Assert.Equal("404", await app.GetAsync("/central"));
        Assert.Equal("ok", await app.GetAsync("/health"));
        Assert.Equal("ok", await app.GetAsync("/health", Code("aa")));
    }

    [Fact]
    public async Task OtherHostsIgnoreTheTokenAndTheOrigin()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var token = Bearer(await app.IssueAsync(A));
        Assert.Equal("bb:bb", await app.Web.GetAsync(B, "/tenant", token, Origin(A)));
        Assert.Equal("404", await app.Web.GetAsync("unknown.example.com", "/tenant", token, Origin(A)));
        Assert.Equal("400", await app.Web.GetAsync(B, "/tenant", Code("aa")));
        var (_, _, response) = await app.Web.SendAsync("GET", B, "/shared/public");
        Assert.Equal("public, max-age=60, s-maxage=600", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task NobodyCanOwnTheSharedHost()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        foreach (var arguments in (string[][])[["tenant:hostname", "aa", "--add=API.example.com"], ["tenant:create", "cc", "--hostname=api.example.com"]])
        {
            var (exitCode, output) = await app.Workspace.TryRunAsync(arguments);
            Assert.NotEqual(0, exitCode);
            Assert.Contains("'api.example.com' serves all tenants, because it is in TENANCY_SHARED_HOSTS.", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task HostnameThatBecameSharedNoLongerSelectsItsOwner()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.RunAsync("tenant:create", "aa", "--hostname=" + Host);
        foreach (var hostname in (string[])[FormerlyOwned, A])
            await workspace.RunAsync("tenant:hostname", "aa", "--add=" + hostname);
        await workspace.RunAsync("tenant:create", "cc", "--hostname=" + SecondHost);
        var app = await TenancyWebApp.StartAsync(workspace, modules: new ShareModule());
        await using var appLifetime = app.ConfigureAwait(true);
        Assert.Equal("400", await app.GetAsync(Host, "/tenant"));
        foreach (var origin in (string[])[Host, SecondHost, FormerlyOwned])
            Assert.Equal("400", await app.GetAsync(Host, "/tenant", Origin(origin)));

        // The addresses of a tenant use its next hostname, and its file links the first shared host.
        Assert.Equal(Host + "," + Host + ",localhost", await app.GetAsync(Host, "/file-hosts/aa", Code("aa")));
        var store = app.Web.Services.GetRequiredService<ITenantStore>();
        var tenants = await store.ListAsync(TenancyWorkspace.Token);
        Assert.Equal([A, null], tenants.Select(static tenant => tenant.Hostname));
        foreach (var tenant in tenants)
        {
            Assert.Equal(tenant, await store.FindAsync(tenant.Id, TenancyWorkspace.Token));
            Assert.Equal(tenant, await store.FindByCodeAsync(tenant.Code, TenancyWorkspace.Token));
        }

        Assert.Equal(tenants[0], await store.FindByHostnameAsync(A, TenancyWorkspace.Token));
        Assert.Contains(Host, await workspace.RunAsync("tenant:hostname", "aa"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreflightSucceedsWithoutATenantWhenThePolicyAllowsIt()
    {
        var app = await StartAsync(
            static services => services.AddCors(static cors => cors.AddDefaultPolicy(static policy =>
                policy.WithOrigins("https://app.example.org").WithHeaders(Header, "Authorization"))),
            static pipeline =>
            {
                pipeline.UseCors();
                pipeline.UseTenancy();
            });
        await using var appLifetime = app.ConfigureAwait(true);
        (string, string)[] preflight = [Origin("app.example.org"), ("Access-Control-Request-Method", "GET"), ("Access-Control-Request-Headers", "x-customer")];
        var (status, _, response) = await app.SendAsync("OPTIONS", "/tenant", preflight);
        Assert.Equal((204, "https://app.example.org"), (status, AllowedOrigin(response)));

        (status, _, response) = await app.SendAsync("OPTIONS", "/tenant", [Origin("evil.example.org"), .. preflight[1..]]);
        Assert.Equal((204, null), (status, AllowedOrigin(response)));

        // A page can read an error of the tenancy package only when it has the CORS headers too.
        (status, _, response) = await app.SendAsync("GET", "/tenant", preflight[0]);
        Assert.Equal((400, "https://app.example.org"), (status, AllowedOrigin(response)));
        (status, _, response) = await app.SendAsync("GET", "/tenant", preflight[0], Code("aa"));
        Assert.Equal((200, "https://app.example.org"), (status, AllowedOrigin(response)));
    }

    [Theory]
    [InlineData("/tenant")]
    [InlineData("/files/~iso/YWE/a.txt")]
    public async Task PreflightThatReachesTenancyExplainsTheOrder(string path)
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var (status, body, _) = await app.SendAsync("OPTIONS", path, Origin("app.example.org"), ("Access-Control-Request-Method", "GET"));
        Assert.Equal(400, status);
        Assert.Equal("A CORS preflight request names no tenant. Call UseCors before UseTenancy.", Json(body, "message"));
    }

    private static string? AllowedOrigin(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) ? values.Single() : null;

    private static string Json(string body, string name)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty(name).GetString()!;
    }

    private sealed class ShareModule : IServiceProviderModule
    {
        public void Register(IServiceCollection services) =>
            services.AddSingleton(static _ => new TenancyOptions
            {
                SharedHosts = [Host, SecondHost],
                CentralHosts = [FormerlyOwned],
                Header = Header,
                CacheLifetime = TimeSpan.Zero,
            }.Validated());
    }
}

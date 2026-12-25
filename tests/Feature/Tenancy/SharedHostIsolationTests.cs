using Larasharp.Framework.Tenancy;
using Xunit;
using static Larasharp.Tests.Feature.Tenancy.SharedHostApp;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Keeps the cached answers and the cookies of two tenants on one host apart.</summary>
public sealed class SharedHostIsolationTests
{
    [Theory]
    [InlineData("/tenant", 200, "private")]
    [InlineData("/shared/public", 200, "max-age=60")]
    [InlineData("/shared/no-store", 200, "no-store")]
    [InlineData("/failure", 500, "no-cache")]
    [InlineData("/unknown", 404, "private")]
    [InlineData("/central", 404, "no-cache")]
    public async Task SharedCachesKeepNoAnswer(string path, int expected, string directive)
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        var (status, _, response) = await app.SendAsync("GET", path, Code("aa"));
        Assert.Equal(expected, status);
        Assert.Contains(directive, response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.True(response.Headers.CacheControl.Private);
        Assert.False(response.Headers.CacheControl.Public);
        Assert.Null(response.Headers.CacheControl.SharedMaxAge);
        var vary = response.Headers.Vary.Select(static name => name.ToUpperInvariant()).ToArray();
        foreach (var name in (string[])["AUTHORIZATION", "ORIGIN", "X-CUSTOMER"])
            Assert.Single(vary, name);
    }

    [Fact]
    public async Task OutputCacheKeepsOneAnswerForEachTenant()
    {
        var app = await StartAsync(static services => services.AddOutputCache(), static pipeline =>
        {
            pipeline.UseTenancy();
            pipeline.UseOutputCache();
        });
        await using var appLifetime = app.ConfigureAwait(true);
        var first = await app.GetAsync("/shared/output-cache", Code("aa"));
        Assert.StartsWith("aa:", first, StringComparison.Ordinal);
        Assert.Equal(first, await app.GetAsync("/shared/output-cache", Code("aa")));
        Assert.StartsWith("bb:", await app.GetAsync("/shared/output-cache", Code("bb")), StringComparison.Ordinal);
        Assert.NotEqual(await app.GetAsync("/tenant", Code("aa")), await app.GetAsync("/tenant", Code("bb")));
    }

    [Theory]
    [InlineData("/shared/output-cache")]
    [InlineData("/shared/response-cache")]
    public async Task CacheWithoutTheTenantInItsKeyStoresNothing(string path)
    {
        var app = await StartAsync(static services => services.AddOutputCache().AddResponseCaching(), static pipeline =>
        {
            pipeline.UseOutputCache();
            pipeline.UseTenancy();
            pipeline.UseResponseCaching();
        });
        await using var appLifetime = app.ConfigureAwait(true);
        Assert.StartsWith("aa:", await app.GetAsync(path, Code("aa")), StringComparison.Ordinal);
        Assert.StartsWith("bb:", await app.GetAsync(path, Code("bb")), StringComparison.Ordinal);
        var own = await app.Web.GetAsync("aa.example.com", path);
        Assert.Equal(own, await app.Web.GetAsync("aa.example.com", path));
    }

    [Fact]
    public async Task ResponseCacheInFrontOfTheTenantIsRefused()
    {
        var app = await StartAsync(static services => services.AddResponseCaching(), static pipeline =>
        {
            pipeline.UseResponseCaching();
            pipeline.UseTenancy();
        });
        await using var appLifetime = app.ConfigureAwait(true);
        Assert.Equal("500", await app.GetAsync("/shared/response-cache", Code("aa")));
        Assert.StartsWith("aa:", await app.Web.GetAsync("aa.example.com", "/shared/response-cache"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachTenantHasItsOwnCookies()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        List<string> browser = ["plain=from another application", "broken", "=empty"];
        foreach (var code in (string[])["aa", "bb"])
        {
            var set = (await app.SendAsync("GET", "/shared/cookies", Code(code))).Response.Headers.GetValues("Set-Cookie").ToArray();
            Assert.Equal(2, set.Length);
            Assert.Contains(set, static cookie => cookie.EndsWith("; path=/; HttpOnly", StringComparison.Ordinal));
            browser.AddRange(set.Select(static cookie => cookie.Split(';')[0]));
        }

        Assert.Equal(browser.Count, browser.Select(static cookie => cookie.Split('=')[0]).Distinct().Count());
        var header = ("Cookie", string.Join("; ", browser));
        foreach (var code in (string[])["aa", "bb"])
        {
            var value = await app.GetAsync("/shared/cookies/value", header, Code(code));
            Assert.StartsWith(code + "|", value, StringComparison.Ordinal);
            Assert.Contains($"plain={code}=1", value, StringComparison.Ordinal);
            Assert.Equal(2, value.Split(';').Length);
        }

        Assert.Equal("none|", await app.GetAsync("/shared/cookies/value", ("Cookie", "tenant=aa; plain=aa"), Code("aa")));
        var own = (await app.Web.SendAsync("GET", "aa.example.com", "/shared/cookies")).Response.Headers.GetValues("Set-Cookie");
        Assert.Contains("plain=aa=1; path=/; HttpOnly", own);
    }

    [Fact]
    public async Task CookiesOfEarlierMiddlewareKeepTheirNames()
    {
        var app = await StartAsync(middleware: static pipeline =>
        {
            pipeline.Use(static (context, next) =>
            {
                context.Items["seen"] = context.Request.Cookies["visitor"];
                context.Response.Headers.Append("Set-Cookie", "visitor=1; path=/");
                context.Response.Headers.Append("Set-Cookie", "plain=early; path=/");
                return next(context);
            });
            pipeline.UseTenancy();
            pipeline.Use(static (context, next) =>
            {
                context.Response.Headers.Append("X-Seen", $"{context.Items["seen"]}|{context.Request.Headers.Cookie}");
                return next(context);
            });
        });
        await using var appLifetime = app.ConfigureAwait(true);
        var (_, _, response) = await app.SendAsync("GET", "/shared/cookies", Code("aa"), ("Cookie", "visitor=1"));
        Assert.Equal("1|", Assert.Single(response.Headers.GetValues("X-Seen")));
        var names = response.Headers.GetValues("Set-Cookie").Select(static cookie => cookie.Split('=')[0]).ToArray();
        Assert.Equal(4, names.Length);
        Assert.Equal(["visitor", "plain"], names[..2]);
        Assert.All(names[2..], static name => Assert.Contains('.', name));
    }

    [Fact]
    public async Task FileUrlsStayOnTheSharedHostWhateverPageAsksForThem()
    {
        var app = await StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:hostname", "aa", "--add=second.example.com");
        foreach (var source in ((string, string)[])[Code("aa"), Origin("aa.example.com"), Origin("second.example.com")])
            Assert.Equal("api.example.com,api.example.com,localhost", await app.GetAsync("/file-hosts/bb", source));
        Assert.Equal("second.example.com,api.example.com,localhost", await app.Web.GetAsync("second.example.com", "/file-hosts/bb"));
    }
}

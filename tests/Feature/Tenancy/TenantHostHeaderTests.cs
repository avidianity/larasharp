using Larasharp.Framework.Http;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Sends hosts that an HTTP client refuses to send, byte by byte.</summary>
public sealed class TenantHostHeaderTests
{
    /// <summary>ASP.NET Core cannot decode invalid punycode, and closes the connection before the application sees the request.</summary>
    private const int ClosedByServer = 0;

    private static readonly string[] OwnTenantOrRefused = ["aa:aa", "400", "404"];
    private const string Http11 = "GET /tenant HTTP/1.1\r\nConnection: close\r\n";

    [Fact]
    public async Task MalformedHostNeverReachesATenantAndNeverBreaksTheServer()
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);
        string[] hosts =
        [
            "", " ", ".", "..", ":", ":80", "[", "[]", "[::1", "[::1]", "[::1]:80", "[::ffff:127.0.0.1]:80", "::1",
            "aa.example.com..", ".aa.example.com", "aa..example.com", "aa.example.com:80:80", "aa.example.com:x",
            "aa.example.com/", "aa.example.com/bb.example.com", "bb.example.com@aa.example.com", "aa.example.com, bb.example.com", "aa.example.com bb.example.com",
            "aa.example.com?x", "aa.example.com#x", "aa.example.com%00", "aa.example.com\0", "aa.example.com\t.x", "a%61.example.com", "http://aa.example.com",
            "xn--.example.com", "xn--a.example.com", "xn--\u00fc.example.com", "\uff41a.example.com", "aa\u3002example.com", "münchen.example.com",
            "*.example.com", "aa_example.com", new string('a', 64) + ".example.com", string.Concat(Enumerable.Repeat("a.", 200)) + "example.com",
        ];

        foreach (var host in hosts)
        {
            var status = await SendAsync(app, $"{Http11}Host: {host}\r\n\r\n");
            Assert.True(status is 400 or 404 || (status == ClosedByServer && host.StartsWith("xn--", StringComparison.Ordinal)), $"Host '{host}' gave {status}.");
        }

        Assert.Equal(200, await SendAsync(app, $"{Http11}Host: aa.example.com\r\n\r\n"));
    }

    [Theory]
    [InlineData("GET /tenant HTTP/1.1\r\nConnection: close\r\n\r\n", 400)]
    [InlineData("GET /tenant HTTP/1.0\r\n\r\n", 404)]
    [InlineData(Http11 + "Host: aa.example.com:99999999999\r\n\r\n", 200)]
    [InlineData(Http11 + "Host: aa.example.com\r\nHost: bb.example.com\r\n\r\n", 400)]
    [InlineData(Http11 + "Host: aa.example.com\r\nHost: aa.example.com\r\n\r\n", 400)]
    [InlineData("GET http://bb.example.com/tenant HTTP/1.1\r\nConnection: close\r\nHost: aa.example.com\r\n\r\n", 400)]
    [InlineData("GET http://aa.example.com/tenant HTTP/1.1\r\nConnection: close\r\nHost: aa.example.com\r\n\r\n", 200)]
    public async Task RequestHasExactlyOneHost(string request, int expected)
    {
        var app = await TenancyWebApp.StartWithTenantsAsync("aa", "bb");
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal(expected, await SendAsync(app, request));
    }

    [Theory]
    [InlineData("bb.example.com", "bb:bb")]
    [InlineData("BB.example.com.:443", "bb:bb")]
    [InlineData("aa.example.com, bb.example.com", "bb:bb")]
    [InlineData("bb.example.com, aa.example.com", "aa:aa")]
    [InlineData("unknown.example.com", "404")]
    [InlineData("[::1]:80", "404")]
    [InlineData("admin.example.com", "404")]
    public async Task LastForwardedHostOfATrustedProxyDecides(string forwarded, string expected)
    {
        var app = await StartBehindProxyAsync(static options => options.ForwardedHeaders = ForwardedHeaders.XForwardedHost);
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal(expected, await app.App.GetAsync("aa.example.com", "/tenant", ("X-Forwarded-Host", forwarded)));
    }

    [Theory]
    [InlineData("[::1")]
    [InlineData("bb.example.com/x")]
    [InlineData("bb.example.com:x")]
    [InlineData("aa.example.com@bb.example.com")]
    public async Task MalformedForwardedHostNeverSelectsAnotherTenant(string forwarded)
    {
        var app = await StartBehindProxyAsync(static options => options.ForwardedHeaders = ForwardedHeaders.All);
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Contains(
            await app.App.GetAsync("aa.example.com", "/tenant", ("X-Forwarded-Host", forwarded), ("X-Forwarded-For", "10.0.0.1"), ("X-Forwarded-Proto", "https")),
            OwnTenantOrRefused);
    }

    [Theory]
    [InlineData("xn--.example.com")]
    [InlineData("xn--a.bb.example.com")]
    public async Task InvalidPunycodeFromAProxyFailsInAspNetCoreBeforeATenantIsChosen(string forwarded)
    {
        var app = await StartBehindProxyAsync(static options => options.ForwardedHeaders = ForwardedHeaders.XForwardedHost);
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal("500", await app.App.GetAsync("aa.example.com", "/tenant", ("X-Forwarded-Host", forwarded)));
        Assert.Equal("aa:aa", await app.App.GetAsync("aa.example.com", "/tenant"));
    }

    [Fact]
    public async Task ForwardedHostOfAnUnknownProxyIsIgnored()
    {
        var app = await StartBehindProxyAsync(static options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.All;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            options.KnownProxies.Add(IPAddress.Parse("10.9.9.9"));
        });
        await using var appLifetime = app.ConfigureAwait(true);

        Assert.Equal("aa:aa", await app.App.GetAsync("aa.example.com", "/tenant", ("X-Forwarded-Host", "bb.example.com"), ("X-Forwarded-For", "10.0.0.1"), ("X-Forwarded-Proto", "https")));
    }

    private static async Task<int> SendAsync(TenancyWebApp app, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, new Uri(app.Web.Urls.Single()).Port, TenancyWorkspace.Token).ConfigureAwait(true);
        var stream = client.GetStream();
        await using var lifetime = stream.ConfigureAwait(true);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request), TenancyWorkspace.Token).ConfigureAwait(true);
        using var reader = new StreamReader(stream);
        var status = await reader.ReadLineAsync(TenancyWorkspace.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), TenancyWorkspace.Token).ConfigureAwait(true);
        return status is null ? ClosedByServer : int.Parse(status.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<ProxiedApp> StartBehindProxyAsync(Action<ForwardedHeadersOptions> configure)
    {
        var workspace = await TenancyWorkspace.CreateAsync().ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(true);
        return new(await TenancyWebApp.StartAsync(workspace, services => services.Configure<HttpOptions>(options => options.ForwardedHeaders = configure)).ConfigureAwait(true), workspace);
    }

    private sealed record ProxiedApp(TenancyWebApp App, TenancyWorkspace Workspace) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync().ConfigureAwait(true);
            await Workspace.DisposeAsync().ConfigureAwait(true);
        }
    }
}

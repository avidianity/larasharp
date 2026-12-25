using Larasharp.Framework.Tenancy.Router;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

/// <summary>The cell can have done the work before it lost the connection, so only the client may decide to send a request again.</summary>
public sealed class RouterRepeatTests
{
    private const string Host = "aa.example.com";
    private const string Scheme = "X-Forwarded-Proto";

    /// <summary>The method, how many requests the connection served before, and the header of a trusted proxy, once for each value.</summary>
    public static TheoryData<string, int, string, string[]> Requests => new()
    {
        { "GET", 0, Scheme, [] },
        { "GET", 1, Scheme, [] },
        { "DELETE", 1, Scheme, [] },
        { "POST", 1, Scheme, [] },
        { "GET", 1, Scheme, ["https"] },
        { "GET", 1, "x-forwarded-proto", ["https"] },
        { "DELETE", 1, "x-forwarded-proto", ["https"] },
        { "GET", 1, "X-FORWARDED-PROTO", ["https", "http"] },
        { "GET", 1, "x-forwarded-proto", [string.Empty] },
        { "GET", 1, "Connection", ["X-Forwarded-Proto"] },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task RequestIsNeverSentTwice(string method, int answersBefore, string header, string[] values)
    {
        var lines = string.Concat(values.Select(value => $"{header}: {value}\r\n"));
        // A length would give the request a body, and the handler repeats only requests without one.
        var length = method == "POST" ? "Content-Length: 0\r\n" : string.Empty;
        foreach (var isReset in (bool[])[false, true])
        {
            await RunAsync(HttpProtocols.Http1, answersBefore, isReset, async router =>
                Assert.StartsWith(
                    "HTTP/1.1 502 ",
                    await router.SendRawAsync($"{method} / HTTP/1.1\r\nHost: {Host}\r\n{length}{lines}Connection: close\r\n\r\n").ConfigureAwait(true),
                    StringComparison.Ordinal)).ConfigureAwait(true);
        }
    }

    [Theory]
    [InlineData(Scheme)]
    [InlineData("x-forwarded-proto")]
    public Task OpeningOfASocketIsNeverSentTwice(string header) => RunAsync(HttpProtocols.Http1, 1, isReset: false, async router =>
    {
        var key = $"Sec-WebSocket-Version: 13\r\nSec-WebSocket-Key: {Convert.ToBase64String(new byte[16])}";
        var answer = await router.SendRawAsync($"GET / HTTP/1.1\r\nHost: {Host}\r\nConnection: Upgrade, close\r\nUpgrade: websocket\r\n{key}\r\n{header}: https\r\n\r\n").ConfigureAwait(true);

        Assert.StartsWith("HTTP/1.1 502 ", answer, StringComparison.Ordinal);
    });

    /// <summary>All names of headers are lowercase in HTTP/2.</summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("DELETE")]
    public Task RequestOfHttp2IsNeverSentTwice(string method) => RunAsync(HttpProtocols.Http2, 1, isReset: false, async router =>
    {
        using var response = await router.SendAsync(method, Host, "/", body: null, (Scheme, "https")).ConfigureAwait(true);

        Assert.Equal((HttpVersion.Version20, HttpStatusCode.BadGateway), (response.Version, response.StatusCode));
    });

    /// <summary>The header protects the request, so nothing may leave without it.</summary>
    [Fact]
    public async Task RequestWithoutTheProtectionDoesNotLeave()
    {
        var cell = new RawCell(1);
        await using var lifetime = cell.ConfigureAwait(true);
        using var client = new CellClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, cell.Address);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Invoker.SendAsync(request, TestContext.Current.CancellationToken)).ConfigureAwait(true);

        Assert.Equal(0, cell.Requests);
    }

    /// <summary>Runs a test on a used connection that the cell closes instead of an answer, and proves that one request arrived.</summary>
    private static async Task RunAsync(HttpProtocols protocols, int answersBefore, bool isReset, Func<RouterApp, Task> test)
    {
        var cell = new RawCell(answersBefore, isReset);
        await using var cellLifetime = cell.ConfigureAwait(true);
        var router = await RouterApp.StartWithAsync(
            builder => builder.Services.Configure<KestrelServerOptions>(options => options.ConfigureEndpointDefaults(endpoint => endpoint.Protocols = protocols)),
            ("ROUTER_TLS_PROXIES", "127.0.0.1")).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);
        router.Serve(cell.Address);
        router.Http.DefaultRequestVersion = protocols == HttpProtocols.Http2 ? HttpVersion.Version20 : HttpVersion.Version11;
        router.Http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        for (var number = 0; number < answersBefore; number++)
            Assert.Equal((200, "OK"), await router.GetAsync(Host, "/").ConfigureAwait(true));

        await test(router).ConfigureAwait(true);

        Assert.Equal(answersBefore + 1, cell.Requests);
    }
}

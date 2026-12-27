using Larasharp.Tests.Support.Tenancy;
using Microsoft.AspNetCore.Http.Features;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

/// <summary>Sends requests through a router to a real server, and looks at what arrives on both sides.</summary>
public sealed class RouterForwardTests
{
    private const string Host = "aa.example.com";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/a%2Fb%252Fc/%C3%A9?x=%20a+b&y=%2f", "/a%2Fb%252Fc/%C3%A9?x=%20a+b&y=%2f")]
    [InlineData("/a//b/%7Euser?", "/a//b/%7Euser?")]
    [InlineData("/", "/")]
    [InlineData("/next?to=http://other/x", "/next?to=http://other/x")]
    [InlineData("http://aa.example.com:8443/abs%2Fx?y=%2f", "/abs%2Fx?y=%2f")]
    [InlineData("http://aa.example.com:8443?y=%2f", "/?y=%2f")]
    [InlineData("http://aa.example.com:8443", "/")]
    public Task HostAndAddressArriveAsTheClientWroteThem(string address, string expected) => RunAsync(
        static context => context.Response.WriteAsync(context.Request.Host.Value + " " + context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget),
        async router =>
        {
            // The server itself refuses an address with a host whose letters differ from the header.
            var host = address is ['/', ..] ? "AA.example.com:8443" : "aa.example.com:8443";
            var answer = await router.SendRawAsync($"GET {address} HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n").ConfigureAwait(true);

            Assert.Contains(host + " " + expected + "\r\n", answer, StringComparison.Ordinal);
        });

    /// <summary>The header Connection names the headers that are only for the next server. The second request only ends the connection.</summary>
    [Fact]
    public Task HeadersOfTheConnectionStayBehind() => RunAsync(
        // Another test in the process can record traces at the same time, and then .NET adds its own header to every request.
        static context => context.Response.WriteAsync("got " + string.Join(',', context.Request.Headers.Keys
            .Where(static name => !name.Equals("traceparent", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))),
        static async router =>
        {
            var answer = await router.SendRawAsync(
                $"GET / HTTP/1.1\r\nHost: {Host}\r\nConnection: x-hop\r\nConnection: Content-Language, X-Forwarded-For, not a name\r\nX-Hop: 1\r\nX-Own: 2\r\nX-Forwarded-For: 1.2.3.4\r\nContent-Language: en\r\n\r\n" +
                $"GET / HTTP/1.1\r\nHost: {Host}\r\nConnection: close\r\n\r\n").ConfigureAwait(true);

            Assert.Contains("got Content-Length,Host,X-Forwarded-For,X-Forwarded-Host,X-Forwarded-Proto,X-Own\r\n", answer, StringComparison.Ordinal);
        },
        ("ROUTER_TLS_PROXIES", "127.0.0.1"));

    [Fact]
    public Task AnswerPassesUnchanged() => RunAsync(
        static context =>
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = "http://other.example.com/next";
            context.Response.Headers.SetCookie = new(["a=1; Path=/", "b=2; HttpOnly"]);
            context.Response.Headers["X-Own"] = "yes";
            return context.Response.WriteAsync("moved");
        },
        static async router =>
        {
            using var response = await router.SendAsync("GET", Host, "/").ConfigureAwait(true);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("http://other.example.com/next", response.Headers.Location?.OriginalString);
            Assert.Equal(["a=1; Path=/", "b=2; HttpOnly"], response.Headers.GetValues("Set-Cookie"));
            Assert.Equal("yes", response.Headers.GetValues("X-Own").Single());
            Assert.Equal("moved", await response.Content.ReadAsStringAsync(Token).ConfigureAwait(true));
        });

    /// <summary>The body is larger than the usual limit of the server, because only the cell decides about the size.</summary>
    [Fact]
    public Task LargeBodyArrivesComplete() => RunAsync(
        static async context => await context.Response.WriteAsync(Convert.ToHexString(await SHA256.HashDataAsync(context.Request.Body, context.RequestAborted).ConfigureAwait(false))).ConfigureAwait(false),
        static async router =>
        {
            var body = RandomNumberGenerator.GetBytes(40 * 1024 * 1024);
            using var content = new ByteArrayContent(body);
            using var response = await router.SendAsync("POST", Host, "/upload", content).ConfigureAwait(true);

            Assert.Equal(Convert.ToHexString(SHA256.HashData(body)), await response.Content.ReadAsStringAsync(Token).ConfigureAwait(true));
        });

    /// <summary>The server sends the second event only after the client has read the first one, so a router that collects events never ends.</summary>
    [Fact]
    public async Task EachServerSentEventArrivesAtOnce()
    {
        var hasFirst = new TaskCompletionSource();
        await RunAsync(
            async context =>
            {
                context.Response.ContentType = "text/event-stream";
                await context.Response.WriteAsync("data: one\n\n").ConfigureAwait(false);
                await context.Response.Body.FlushAsync().ConfigureAwait(false);
                await hasFirst.Task.ConfigureAwait(false);
                await context.Response.WriteAsync("data: two\n\n").ConfigureAwait(false);
            },
            async router =>
            {
                using var response = await router.SendAsync("GET", Host, "/events").ConfigureAwait(true);
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Token).ConfigureAwait(true));

                Assert.Equal("data: one", await reader.ReadLineAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(true));
                hasFirst.SetResult();
                Assert.Equal("\ndata: two\n\n", await reader.ReadToEndAsync(Token).ConfigureAwait(true));
            }).ConfigureAwait(true);
    }

    [Fact]
    public async Task TheCellLearnsThatTheClientLeft()
    {
        var (started, left) = (new TaskCompletionSource(), new TaskCompletionSource());
        await RunAsync(
            async context =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                left.SetResult();
            },
            async router =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/slow");
                request.Headers.Host = Host;
                using var cancellation = new CancellationTokenSource();
                var answer = router.Http.SendAsync(request, cancellation.Token);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(true);
                await cancellation.CancelAsync().ConfigureAwait(true);

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer).ConfigureAwait(true);
                await left.Task.WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(true);
            }).ConfigureAwait(true);
    }

    [Fact]
    public Task SocketPassesMessagesAndTheCloseCode() => RunAsync(
        static async context =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync("chat").ConfigureAwait(false);
            var buffer = new byte[100];
            var message = await socket.ReceiveAsync(buffer, context.RequestAborted).ConfigureAwait(false);
            await socket.SendAsync(buffer.AsMemory(0, message.Count), message.MessageType, message.EndOfMessage, context.RequestAborted).ConfigureAwait(false);
            await socket.CloseAsync((WebSocketCloseStatus)4101, "elsewhere", context.RequestAborted).ConfigureAwait(false);
        },
        static async router =>
        {
            using var socket = new ClientWebSocket();
            socket.Options.SetRequestHeader("Host", Host);
            socket.Options.AddSubProtocol("chat");
            await socket.ConnectAsync(new UriBuilder(router.Address) { Scheme = "ws" }.Uri, Token).ConfigureAwait(true);
            await socket.SendAsync("hello"u8.ToArray(), WebSocketMessageType.Text, endOfMessage: true, Token).ConfigureAwait(true);
            var buffer = new byte[100];
            var message = await socket.ReceiveAsync(buffer, Token).ConfigureAwait(true);

            Assert.Equal("chat", socket.SubProtocol);
            Assert.Equal("hello"u8.ToArray(), buffer[..message.Count]);
            Assert.Equal(WebSocketMessageType.Close, (await socket.ReceiveAsync(buffer, Token).ConfigureAwait(true)).MessageType);
            Assert.Equal((4101, "elsewhere"), ((int)socket.CloseStatus!, socket.CloseStatusDescription));
        });

    [Fact]
    public Task ClientCannotChooseItsForwardedHeaders() => RunAsync(ShowForwardedAsync, static async router =>
        Assert.Equal(
            (200, "X-Forwarded-For=127.0.0.1;X-Forwarded-Host=aa.example.com;X-Forwarded-Proto=http"),
            await router.GetAsync(Host, "/", ForgedHeaders).ConfigureAwait(true)));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.9.9.9/8")]
    [InlineData("10.0.0.0/8, 127.0.0.0/8")]
    public Task TlsProxyKeepsItsForwardedHeaders(string proxies) => RunAsync(
        ShowForwardedAsync,
        static async router => Assert.Equal(
            (200, "Forwarded=for=1.2.3.4;X-Forwarded-For=1.2.3.4, 5.6.7.8;X-Forwarded-Host=aa.example.com;X-Forwarded-Prefix=/x;X-Forwarded-Proto=https"),
            await router.GetAsync(Host, "/", ForgedHeaders).ConfigureAwait(true)),
        ("ROUTER_TLS_PROXIES", proxies));

    private static readonly (string Name, string Value)[] ForgedHeaders =
    [
        ("X-Forwarded-For", "1.2.3.4, 5.6.7.8"), ("X-Forwarded-Proto", "https"), ("X-Forwarded-Prefix", "/x"), ("Forwarded", "for=1.2.3.4"),
    ];

    private static Task ShowForwardedAsync(HttpContext context) => context.Response.WriteAsync(string.Join(';', context.Request.Headers
        .Where(static header => header.Key.Contains("Forwarded", StringComparison.OrdinalIgnoreCase))
        .OrderBy(static header => header.Key, StringComparer.Ordinal)
        .Select(static header => $"{header.Key}={header.Value}")));

    private static async Task RunAsync(RequestDelegate answer, Func<RouterApp, Task> test, params (string Name, string Value)[] settings)
    {
        var cell = await TestCell.StartAsync(answer).ConfigureAwait(true);
        await using var cellLifetime = cell.ConfigureAwait(true);
        var router = await RouterApp.ServeAsync(cell.Address, settings).ConfigureAwait(true);
        await using var routerLifetime = router.ConfigureAwait(true);
        await test(router).ConfigureAwait(true);
    }
}

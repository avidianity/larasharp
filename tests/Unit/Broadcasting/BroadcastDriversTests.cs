using System.Net;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastDriversTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NullAndArrayDriversDeliverAuthorizeAndClear()
    {
        var nullDriver = new NullBroadcastDriver();
        Assert.Equal("null", nullDriver.Name);
        await nullDriver.BroadcastAsync(["news"], "NewsPosted", new Dictionary<string, object?> { ["id"] = 1 }, null, Token);
        var nullAuth = await nullDriver.AuthorizeAsync("private-news", "123.456", null, Token);
        Assert.True(nullAuth.Authorized);

        var arrayDriver = new ArrayBroadcastDriver();
        Assert.Equal("array", arrayDriver.Name);
        await arrayDriver.BroadcastAsync(["orders.1", "orders.2"], "OrderUpdated", new Dictionary<string, object?> { ["status"] = "paid" }, "10.20", Token);

        var record = Assert.Single(arrayDriver.Sent);
        Assert.Equal(["orders.1", "orders.2"], record.Channels);
        Assert.Equal("OrderUpdated", record.EventName);
        Assert.Equal("paid", record.Payload["status"]);
        Assert.Equal("10.20", record.SocketId);
        Assert.Equal("array", record.Connection);

        var arrayAuth = await arrayDriver.AuthorizeAsync("presence-orders.1", "10.20", new { user_id = "7" }, Token);
        Assert.True(arrayAuth.Authorized);
        Assert.Equal("array:10.20:presence-orders.1", arrayAuth.Auth);
        Assert.Contains("user_id", arrayAuth.ChannelData, StringComparison.Ordinal);

        arrayDriver.Clear();
        Assert.Empty(arrayDriver.Sent);
    }

    [Fact]
    public async Task LogBroadcastDriverSupportsDirectLoggerStructuredLogAndScopedLogger()
    {
        var directLogger = new BroadcastLogSpy();
        var direct = new LogBroadcastDriver(directLogger);
        Assert.Equal("log", direct.Name);
        await direct.BroadcastAsync(["alerts"], "AlertRaised", new Dictionary<string, object?>(), "5.6", Token);
        Assert.Contains(directLogger.Messages, line => line.Contains("AlertRaised", StringComparison.Ordinal) && line.Contains("alerts", StringComparison.Ordinal));
        Assert.True((await direct.AuthorizeAsync("private-alerts", "5.6", null, Token)).Authorized);

        var structuredEntries = new List<string>();
        await using var structuredProvider = new ServiceCollection()
            .AddSingleton<IStructuredLog>(new RecordingStructuredLog(structuredEntries))
            .BuildServiceProvider();
        var structuredDriver = new LogBroadcastDriver(structuredProvider.GetRequiredService<IServiceScopeFactory>());
        await structuredDriver.BroadcastAsync(["chat"], "MessageSent", new Dictionary<string, object?>(), null, Token);
        Assert.Single(structuredEntries, entry => entry.Contains("MessageSent", StringComparison.Ordinal));

        var scopedLogger = new BroadcastLogSpy();
        await using var scopedProvider = new ServiceCollection()
            .AddSingleton<ILogger<LogBroadcastDriver>>(scopedLogger)
            .BuildServiceProvider();
        var scopedDriver = new LogBroadcastDriver(scopedProvider.GetRequiredService<IServiceScopeFactory>());
        await scopedDriver.BroadcastAsync(["feed"], "FeedUpdated", new Dictionary<string, object?>(), null, Token);
        Assert.Single(scopedLogger.Messages, line => line.Contains("FeedUpdated", StringComparison.Ordinal));

        await using var emptyProvider = new ServiceCollection().BuildServiceProvider();
        var unconfigured = new LogBroadcastDriver(emptyProvider.GetRequiredService<IServiceScopeFactory>());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unconfigured.BroadcastAsync(["feed"], "FeedUpdated", new Dictionary<string, object?>(), null, Token));
    }

    [Fact]
    public async Task PusherDriverSignsRestRequestsBatchesChannelsAndSignsChannelAuth()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var captured = new List<(Uri Uri, string Body)>();
        using var handler = new StubHttpHandler(async (request, token) =>
        {
            var body = await request.Content!.ReadAsStringAsync(token).ConfigureAwait(false);
            captured.Add((request.RequestUri!, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        });
        using var client = new HttpClient(handler);
        var options = new PusherBroadcastOptions("app-1", "key-1", new Secret("secret-1"), Cluster: "us2");
        var driver = new PusherBroadcastDriver(client, options, clock);
        Assert.Equal("pusher", driver.Name);

        await driver.BroadcastAsync(["orders.1"], "OrderShipped", new Dictionary<string, object?> { ["id"] = 42 }, "123.456", Token);

        var (uri, body) = Assert.Single(captured);
        Assert.Equal("https", uri.Scheme);
        Assert.Equal("api-us2.pusher.com", uri.Host);
        Assert.Equal("/apps/app-1/events", uri.AbsolutePath);

        var expectedQuery = BroadcastSigning.BuildRestQueryString(
            "key-1", new Secret("secret-1"), "/apps/app-1/events", Encoding.UTF8.GetBytes(body), clock.GetUtcNow());
        Assert.Equal("?" + expectedQuery, uri.Query);

        using var doc = JsonDocument.Parse(body);
        Assert.Equal("OrderShipped", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal("123.456", doc.RootElement.GetProperty("socket_id").GetString());
        Assert.Equal("orders.1", doc.RootElement.GetProperty("channels")[0].GetString());
        Assert.Contains("\"id\":42", doc.RootElement.GetProperty("data").GetString(), StringComparison.Ordinal);

        // Batching over 100 channels splits into two HTTP requests.
        captured.Clear();
        var manyChannels = Enumerable.Range(1, 105).Select(i => $"ch.{i}").ToArray();
        await driver.BroadcastAsync(manyChannels, "BulkEvent", new Dictionary<string, object?>(), null, Token);
        Assert.Equal(2, captured.Count);

        // Channel signing for private, encrypted private, and presence channels.
        var privateAuth = await driver.AuthorizeAsync("private-orders.1", "123.456", null, Token);
        Assert.True(privateAuth.Authorized);
        Assert.Null(privateAuth.SharedSecret);
        Assert.True(BroadcastSigning.VerifyChannelAuth("key-1", new Secret("secret-1"), "private-orders.1", "123.456", privateAuth.Auth));
        Assert.False(BroadcastSigning.VerifyChannelAuth("key-1", new Secret("secret-1"), "private-orders.1", "123.456", "key-1:bad"));
        Assert.False(BroadcastSigning.VerifyChannelAuth("key-1", new Secret("secret-1"), "private-orders.1", "123.456", ""));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            driver.AuthorizeAsync("private-encrypted-orders.1", "123.456", null, Token));

        var masterKey = new Secret(Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()));
        const string encryptedChannel = "private-encrypted-orders.1";
        var encryptedDriver = new PusherBroadcastDriver(client, options, clock, "pusher", masterKey);
        var encryptedAuth = await encryptedDriver.AuthorizeAsync(encryptedChannel, "123.456", null, Token);
        Assert.True(encryptedAuth.Authorized);
        Assert.NotNull(encryptedAuth.SharedSecret);
        Assert.Equal(32, Convert.FromBase64String(encryptedAuth.SharedSecret).Length);

        // Broadcast to private-encrypted-* encrypts the data payload with AES-256-GCM.
        captured.Clear();
        await encryptedDriver.BroadcastAsync(
            [encryptedChannel],
            "SecretOrder",
            new Dictionary<string, object?> { ["secret"] = "classified" },
            null,
            Token);
        var (_, encryptedBody) = Assert.Single(captured);
        using var encryptedDoc = JsonDocument.Parse(encryptedBody);
        var envelopeJson = encryptedDoc.RootElement.GetProperty("data").GetString()!;
        Assert.DoesNotContain("classified", envelopeJson, StringComparison.Ordinal);
        var decryptedJson = BroadcastSigning.DecryptPayload(encryptedAuth.SharedSecret, encryptedChannel, envelopeJson);
        Assert.Contains("\"secret\":\"classified\"", decryptedJson, StringComparison.Ordinal);

        var presenceAuth = await driver.AuthorizeAsync("presence-chat.1", "123.456", new { user_id = "7", user_info = new { name = "Ada" } }, Token);
        Assert.True(presenceAuth.Authorized);
        Assert.True(BroadcastSigning.VerifyChannelAuth("key-1", new Secret("secret-1"), "presence-chat.1", "123.456", presenceAuth.Auth, presenceAuth.ChannelData));
    }

    [Fact]
    public async Task PusherDriverSupportsReverbHostAndThrowsOnHttpError()
    {
        Uri? capturedUri = null;
        using var handler = new StubHttpHandler((request, _) =>
        {
            capturedUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("upstream unavailable"),
            });
        });
        using var client = new HttpClient(handler);
        var options = new PusherBroadcastOptions("reverb-1", "rkey", new Secret("rsec"), Host: "localhost", Port: 8080, Scheme: "http", Encrypted: false);
        var driver = new PusherBroadcastDriver(client, options, name: "reverb");
        Assert.Equal("reverb", driver.Name);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            driver.BroadcastAsync(["news"], "Headline", new Dictionary<string, object?>(), null, Token));
        Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.Equal("http://localhost:8080/apps/reverb-1/events", capturedUri!.GetLeftPart(UriPartial.Path));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class BroadcastLogSpy : ILogger<LogBroadcastDriver>
    {
        public List<string> Messages { get; } = [];
        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel < LogLevel.Information)
                return;
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class RecordingStructuredLog(List<string> lines) : IStructuredLog
    {
        public Task DebugAsync(string message, CancellationToken cancellationToken) => Append(message, cancellationToken);
        public Task InfoAsync(string message, CancellationToken cancellationToken) => Append(message, cancellationToken);
        public Task WarningAsync(string message, CancellationToken cancellationToken) => Append(message, cancellationToken);
        public Task ErrorAsync(string message, CancellationToken cancellationToken) => Append(message, cancellationToken);

        private Task Append(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lines.Add(message);
            return Task.CompletedTask;
        }
    }
}

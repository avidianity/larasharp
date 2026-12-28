using System.Net;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting.Pusher;

public sealed class PusherBroadcastDriverTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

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

        await driver.BroadcastAsync(BroadcastMessage.Prepare(["orders.1"], "OrderShipped", new Dictionary<string, object?> { ["id"] = 42 }, socketId: "123.456"), Token);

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
        await driver.BroadcastAsync(BroadcastMessage.Prepare(manyChannels, "BulkEvent", new Dictionary<string, object?>()), Token);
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

        // Broadcast to private-encrypted-* encrypts the data payload.
        captured.Clear();
        await encryptedDriver.BroadcastAsync(BroadcastMessage.Prepare([encryptedChannel], "SecretOrder", new Dictionary<string, object?> { ["secret"] = "classified" }, new BroadcastEncrypter(masterKey)), Token);
        var (_, encryptedBody) = Assert.Single(captured);
        using var encryptedDoc = JsonDocument.Parse(encryptedBody);
        var envelopeJson = encryptedDoc.RootElement.GetProperty("data").GetString()!;
        Assert.DoesNotContain("classified", envelopeJson, StringComparison.Ordinal);
        var decryptedJson = BroadcastEncrypter.Decrypt(encryptedAuth.SharedSecret, envelopeJson);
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
        var options = new PusherBroadcastOptions("reverb-1", "rkey", new Secret("rsec"), Host: "localhost", Port: 8080, Scheme: "http");
        var driver = new PusherBroadcastDriver(client, options, name: "reverb");
        Assert.Equal("reverb", driver.Name);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            driver.BroadcastAsync(BroadcastMessage.Prepare(["news"], "Headline", new Dictionary<string, object?>()), Token));
        Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.Equal("http://localhost:8080/apps/reverb-1/events", capturedUri!.GetLeftPart(UriPartial.Path));
    }

    [Theory]
    [InlineData("pusher")]
    [InlineData("reverb")]
    public async Task HostedServiceRefusesWorkInsideScope(string name)
    {
        var scope = new SettableScope { Current = "aa" };
        using var http = new HttpClient();
        var driver = new PusherBroadcastDriver(
            http, new PusherBroadcastOptions("1", "key", new("secret"), "service.example.com"), TimeProvider.System, name, encryptionMasterKey: null, scope);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => driver.BroadcastAsync(BroadcastMessage.Prepare(["orders"], "saved", new Dictionary<string, object?>()), TestContext.Current.CancellationToken));
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => driver.AuthorizeAsync("private-orders", "1.1", cancellationToken: TestContext.Current.CancellationToken));

        scope.Current = null;
        Assert.StartsWith("key:", (await driver.AuthorizeAsync("private-orders", "1.1", cancellationToken: TestContext.Current.CancellationToken)).Auth, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequestBodyKeepsItsExactBytes()
    {
        List<string> bodies = [];
        using var handler = new StubHttpHandler(async (request, token) =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync(token).ConfigureAwait(false));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        var driver = new PusherBroadcastDriver(client, new PusherBroadcastOptions("1", "k", new Secret("s")));

        await driver.BroadcastAsync(BroadcastMessage.Prepare(["a", "b"], "né<w>", new Dictionary<string, object?> { ["id"] = 42 }, socketId: "1.2"), Token);
        await driver.BroadcastAsync(BroadcastMessage.Prepare(["a"], "new", new Dictionary<string, object?>()), Token);
        await driver.BroadcastAsync(BroadcastMessage.Prepare([], "ignored", new Dictionary<string, object?>()), Token);

        Assert.Equal(
            [
                """{"name":"n\u00E9\u003Cw\u003E","channels":["a","b"],"data":"{\u0022id\u0022:42}","socket_id":"1.2"}""",
                """{"name":"new","channels":["a"],"data":"{}"}""",
            ],
            bodies);
    }

    [Fact]
    public async Task EventThatCannotBeEncryptedSendsNoPart()
    {
        var requests = 0;
        using var handler = new StubHttpHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var client = new HttpClient(handler);
        var driver = new PusherBroadcastDriver(client, new PusherBroadcastOptions("1", "k", new Secret("s")));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => driver.BroadcastAsync(BroadcastMessage.Prepare(["orders", "private-encrypted-x"], "saved", new Dictionary<string, object?> { ["card"] = "4111" }, new BroadcastEncrypter(null)), Token));

        Assert.StartsWith("BROADCAST_ENCRYPTION_MASTER_KEY is required", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, requests);
    }

    [Theory]
    [InlineData("pusher", "PUSHER")]
    [InlineData("reverb", "REVERB")]
    public async Task ProviderRegistersDriverAndEncryption(string name, string prefix)
    {
        using var fixture = new Fixture();
        await using (var bare = Build(fixture))
            Assert.Throws<InvalidOperationException>(() => bare.GetRequiredKeyedService<IBroadcastDriver>(name));

        await File.AppendAllTextAsync(
            fixture.PathName, $"\nBROADCAST_CONNECTION={name}\n{prefix}_APP_ID=1\n{prefix}_APP_KEY=k\n{prefix}_APP_SECRET=s\nREVERB_HOST=localhost\n", Token);
        await using var provider = Build(fixture);
        var driver = Assert.IsType<PusherBroadcastDriver>(provider.GetRequiredService<IBroadcastDriver>());
        Assert.Equal(name, driver.Name);
        Assert.IsType<BroadcastEncrypter>(provider.GetRequiredService<IBroadcastEncrypter>());
    }

    private static ServiceProvider Build(Fixture fixture)
    {
        var services = new ServiceCollection().AddSingleton(SettingsStore.Load(fixture.PathName));
        new BroadcastingServiceProvider().Register(services);
        new EncryptionBroadcastingServiceProvider().Register(services);
        new PusherBroadcastingServiceProvider().Register(services);
        return services.BuildServiceProvider();
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}

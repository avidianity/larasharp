using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Tests.Support.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Xunit;

namespace Larasharp.Tests.Feature.Broadcasting;

public sealed class BroadcastWebSocketAndAuthTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EndToEndWebSocketServerAuthEndpointWhispersPresenceAndBackplane()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, """

            BROADCAST_CONNECTION=websocket
            BROADCAST_WEBSOCKET_KEY=test-app-key
            BROADCAST_WEBSOCKET_SECRET=test-app-secret
            BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES=4096
            """, Token);
        var options = ApplicationOptions.Load(fixture.PathName);
        var backplane = new InMemoryBackplane();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<IBroadcastBackplane>(backplane);
        var providerRegistry = new ProviderRegistry();
        providerRegistry.Register(builder.Services, new BroadcastingServiceProvider(channels =>
        {
            channels.Channel("orders.{id}", (_, parameters) => parameters["id"] == "42");
            channels.Channel("chat.{room}", (user, _, _) => Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["id"] = user.FindFirstValue(ClaimTypes.NameIdentifier),
                ["name"] = user.Identity?.Name,
            }));
        }));
        providerRegistry.Attach(builder.Services);

        await using var app = builder.Build();
        app.UseWebSockets();
        app.Use((context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-User", out var userId))
            {
                var name = context.Request.Headers["X-Test-Name"].FirstOrDefault() ?? userId.ToString();
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                    new Claim(ClaimTypes.Name, name),
                ], "Test"));
            }
            return next(context);
        });
        app.UseBroadcastingSocketId();
        app.MapBroadcastingAuth();
        app.MapBroadcastingWebSockets();
        app.MapGet("/socket-echo", (IBroadcaster broadcaster) => broadcaster.GetCurrentSocketId() ?? "none");

        var broadcaster = app.Services.GetRequiredService<IBroadcaster>();
        var hub = app.Services.GetRequiredService<BroadcastWebSocketHub>();
        await app.StartAsync(Token);

        var baseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        var wsUri = new Uri($"ws://{baseAddress.Host}:{baseAddress.Port}/app/test-app-key");
        using var http = new HttpClient { BaseAddress = baseAddress };

        // 1. Socket ID header middleware & HTTP auth edge cases.
        using (var echoRequest = new HttpRequestMessage(HttpMethod.Get, "/socket-echo"))
        {
            echoRequest.Headers.Add(BroadcastEndpointExtensions.SocketIdHeader, "77.88");
            using var echoResponse = await http.SendAsync(echoRequest, Token);
            Assert.Equal("77.88", await echoResponse.Content.ReadAsStringAsync(Token));
        }

        using (var missingParams = await http.PostAsJsonAsync("/broadcasting/auth", new { }, Token))
            Assert.Equal(HttpStatusCode.BadRequest, missingParams.StatusCode);

        using (var badJsonContent = new StringContent("{bad", Encoding.UTF8, "application/json"))
        using (var badJson = await http.PostAsync(new Uri("/broadcasting/auth", UriKind.Relative), badJsonContent, Token))
            Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);

        using (var nonObjectContent = new StringContent("[]", Encoding.UTF8, "application/json"))
        using (var nonObjectJson = await http.PostAsync(new Uri("/broadcasting/auth", UriKind.Relative), nonObjectContent, Token))
            Assert.Equal(HttpStatusCode.BadRequest, nonObjectJson.StatusCode);

        using (var plainContent = new StringContent("raw", Encoding.UTF8, "text/plain"))
        using (var plainText = await http.PostAsync(new Uri("/broadcasting/auth", UriKind.Relative), plainContent, Token))
            Assert.Equal(HttpStatusCode.BadRequest, plainText.StatusCode);

        using (var headerFallbackRequest = new HttpRequestMessage(HttpMethod.Post, "/broadcasting/auth")
        {
            Content = JsonContent.Create(new { channel_name = "private-orders.42" }),
        })
        {
            headerFallbackRequest.Headers.Add("X-Test-User", "u1");
            headerFallbackRequest.Headers.Add(BroadcastEndpointExtensions.SocketIdHeader, "99.11");
            using var headerFallbackResponse = await http.SendAsync(headerFallbackRequest, Token);
            Assert.Equal(HttpStatusCode.OK, headerFallbackResponse.StatusCode);
        }

        using (var unauth = await http.PostAsJsonAsync("/broadcasting/auth", new { channel_name = "private-orders.42", socket_id = "1.1" }, Token))
            Assert.Equal(HttpStatusCode.Forbidden, unauth.StatusCode);

        using (var nonWs = await http.GetAsync(new Uri("/app/test-app-key", UriKind.Relative), Token))
            Assert.Equal(HttpStatusCode.BadRequest, nonWs.StatusCode);

        // 2. Wrong app key returns pusher:error (4001) and closes.
        using (var badSocket = new ClientWebSocket())
        {
            await badSocket.ConnectAsync(new Uri($"ws://{baseAddress.Host}:{baseAddress.Port}/app/wrong-key"), Token);
            var err = await ReceiveJsonAsync(badSocket);
            Assert.Equal("pusher:error", err.GetProperty("event").GetString());
            Assert.Contains("4001", err.GetProperty("data").GetString(), StringComparison.Ordinal);
        }

        // 3. Connect two WebSocket clients, verify connection_established + ping/pong + public broadcast + toOthers.
        using var ws1 = new ClientWebSocket();
        using var ws2 = new ClientWebSocket();
        await ws1.ConnectAsync(wsUri, Token);
        await ws2.ConnectAsync(wsUri, Token);

        var socketId1 = ReadSocketId(await ReceiveJsonAsync(ws1));
        var socketId2 = ReadSocketId(await ReceiveJsonAsync(ws2));
        Assert.NotEqual(socketId1, socketId2);
        Assert.Equal(2, hub.ConnectedCount);

        await SendJsonAsync(ws1, new { @event = "pusher:ping", data = new { } });
        Assert.Equal("pusher:pong", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());

        // Invalid frame, invalid subscribe payload, unknown event, and binary frames are handled safely.
        await ws1.SendAsync(Encoding.UTF8.GetBytes("{invalid"), WebSocketMessageType.Text, true, Token);
        Assert.Equal("pusher:error", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());
        await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = 123 });
        Assert.Equal("pusher:error", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());
        await SendJsonAsync(ws1, new { @event = "unknown:event", data = new { } });
        await ws1.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, Token);

        // Signed presence channel with invalid channel_data returns 4009.
        var badPresenceSig = BroadcastSigning.Authorize("test-app-key", new("test-app-secret"), "presence-chat.bad", socketId1, "{bad");
        await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = new { channel = "presence-chat.bad", auth = badPresenceSig.Auth, channel_data = "{bad" } });
        Assert.Equal("pusher:error", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());

        await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = new { channel = "news" } });
        await SendJsonAsync(ws2, new { @event = "pusher:subscribe", data = new { channel = "news" } });
        Assert.Equal("pusher_internal:subscription_succeeded", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());
        Assert.Equal("pusher_internal:subscription_succeeded", (await ReceiveJsonAsync(ws2)).GetProperty("event").GetString());

        await broadcaster.BroadcastAsync(["news"], "Breaking", new Dictionary<string, object?> { ["title"] = "Hello" }, socketId: socketId1, cancellationToken: Token);
        var receivedBy2 = await ReceiveJsonAsync(ws2);
        Assert.Equal("Breaking", receivedBy2.GetProperty("event").GetString());
        Assert.Equal("news", receivedBy2.GetProperty("channel").GetString());
        Assert.Contains("Hello", receivedBy2.GetProperty("data").GetString(), StringComparison.Ordinal);

        // Remote backplane message fans out locally.
        await backplane.DeliverRemoteAsync(new BroadcastBackplaneMessage("remote-node", ["news"], "RemoteEvent", "{\"ok\":true}", null));
        Assert.Equal("RemoteEvent", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());
        Assert.Equal("RemoteEvent", (await ReceiveJsonAsync(ws2)).GetProperty("event").GetString());

        // 4. Private channel auth (form-urlencoded), bad auth rejection, whisper validation & delivery.
        await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = new { channel = "private-orders.42", auth = "bad" } });
        Assert.Equal("pusher:error", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());

        var privAuth1 = await AuthorizeFormAsync(http, "u1", "Alice", "private-orders.42", socketId1);
        var privAuth2 = await AuthorizeJsonAsync(http, "u2", "Bob", "private-orders.42", socketId2);
        await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = new { channel = "private-orders.42", auth = privAuth1.Auth } });
        await SendJsonAsync(ws2, new { @event = "pusher:subscribe", data = new { channel = "private-orders.42", auth = privAuth2.Auth } });
        Assert.Equal("pusher_internal:subscription_succeeded", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());
        Assert.Equal("pusher_internal:subscription_succeeded", (await ReceiveJsonAsync(ws2)).GetProperty("event").GetString());

        // Whisper on public channel is rejected; whisper on private channel reaches ws2 only.
        await SendJsonAsync(ws1, new { @event = "client-typing", channel = "news", data = new { typing = true } });
        Assert.Equal("pusher:error", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());

        await SendJsonAsync(ws1, new { @event = "client-typing", channel = "private-orders.42", data = new { typing = true } });
        var whisper = await ReceiveJsonAsync(ws2);
        Assert.Equal("client-typing", whisper.GetProperty("event").GetString());
        Assert.Equal("private-orders.42", whisper.GetProperty("channel").GetString());

        // 5. Presence channel join, member_added, and member_removed on disconnect.
        var presAuth1 = await AuthorizeJsonAsync(http, "u1", "Alice", "presence-chat.lobby", socketId1);
        var presAuth2 = await AuthorizeJsonAsync(http, "u2", "Bob", "presence-chat.lobby", socketId2);
        await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = new { channel = "presence-chat.lobby", auth = presAuth1.Auth, channel_data = presAuth1.ChannelData } });
        var sub1 = await ReceiveJsonAsync(ws1);
        Assert.Equal("pusher_internal:subscription_succeeded", sub1.GetProperty("event").GetString());
        Assert.Contains("\"count\":1", sub1.GetProperty("data").GetString(), StringComparison.Ordinal);

        await SendJsonAsync(ws2, new { @event = "pusher:subscribe", data = new { channel = "presence-chat.lobby", auth = presAuth2.Auth, channel_data = presAuth2.ChannelData } });
        var sub2 = await ReceiveJsonAsync(ws2);
        Assert.Equal("pusher_internal:subscription_succeeded", sub2.GetProperty("event").GetString());
        Assert.Contains("\"count\":2", sub2.GetProperty("data").GetString(), StringComparison.Ordinal);

        var added = await ReceiveJsonAsync(ws1);
        Assert.Equal("pusher_internal:member_added", added.GetProperty("event").GetString());
        Assert.Contains("\"user_id\":\"u2\"", added.GetProperty("data").GetString(), StringComparison.Ordinal);

        await SendJsonAsync(ws2, new { @event = "pusher:unsubscribe", data = new { channel = "news" } });
        await ws2.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", Token);
        var removed = await ReceiveJsonAsync(ws1);
        Assert.Equal("pusher_internal:member_removed", removed.GetProperty("event").GetString());
        Assert.Contains("\"user_id\":\"u2\"", removed.GetProperty("data").GetString(), StringComparison.Ordinal);

        await SendJsonAsync(ws1, new { @event = "pusher:unsubscribe", data = new { channel = "presence-chat.lobby" } });
        await SendJsonAsync(ws1, new { @event = "pusher:unsubscribe", data = 123 });

        // 6. Oversized message triggers pusher:error (4301) and MessageTooBig close.
        var huge = new string('x', 5000);
        await SendJsonAsync(ws1, new { @event = "pusher:ping", data = new { huge } });
        var tooBig = await ReceiveJsonAsync(ws1);
        Assert.Equal("pusher:error", tooBig.GetProperty("event").GetString());
        Assert.Contains("4301", tooBig.GetProperty("data").GetString(), StringComparison.Ordinal);
        var closeFrame = await ws1.ReceiveAsync(new byte[128], Token);
        Assert.Equal(WebSocketMessageType.Close, closeFrame.MessageType);
        Assert.Equal(WebSocketCloseStatus.MessageTooBig, closeFrame.CloseStatus);

        await app.StopAsync(Token);
    }

    [Fact]
    public async Task PreflightPermitsOptInBroadcastingEndpointsAndStillRejectsArbitraryMinimalRoutes()
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName);

        await using var allowedApp = BuildHttpFrameworkApp(options, fixture.Root, endpoints =>
        {
            endpoints.MapBroadcastingAuth();
            endpoints.MapBroadcastingWebSockets();
        });
        await allowedApp.StartAsync(Token);
        var address = allowedApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };
        using var badAuth = await client.PostAsJsonAsync("/broadcasting/auth", new { }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, badAuth.StatusCode);
        await allowedApp.StopAsync(Token);

        await using var rejectedApp = BuildHttpFrameworkApp(options, fixture.Root, endpoints =>
        {
            endpoints.MapGet("/rogue-minimal", () => "nope");
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => rejectedApp.StartAsync(Token));
    }

    private static WebApplication BuildHttpFrameworkApp(ApplicationOptions options, string root, Action<WebApplication> mapRoutes)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(MessageCatalog.Load(root));
        new FoundationServiceProvider().Register(builder.Services);
        new HttpServiceProvider(null).Register(builder.Services);
        HttpServiceProvider.RegisterPreflight(builder.Services);
        new BroadcastingServiceProvider().Register(builder.Services);
        var app = builder.Build();
        app.UseHttpFramework(mapRoutes);
        return app;
    }

    private static string ReadSocketId(JsonElement established)
    {
        Assert.Equal("pusher:connection_established", established.GetProperty("event").GetString());
        using var inner = JsonDocument.Parse(established.GetProperty("data").GetString()!);
        return inner.RootElement.GetProperty("socket_id").GetString()!;
    }

    private static async Task<(string Auth, string? ChannelData)> AuthorizeFormAsync(
        HttpClient http, string userId, string userName, string channel, string socketId)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["channel_name"] = channel,
            ["socket_id"] = socketId,
        });
        return await SendAuthAsync(http, userId, userName, content).ConfigureAwait(false);
    }

    private static async Task<(string Auth, string? ChannelData)> AuthorizeJsonAsync(
        HttpClient http, string userId, string userName, string channel, string socketId)
    {
        using var content = JsonContent.Create(new { channel_name = channel, socket_id = socketId });
        return await SendAuthAsync(http, userId, userName, content).ConfigureAwait(false);
    }

    private static async Task<(string Auth, string? ChannelData)> SendAuthAsync(
        HttpClient http, string userId, string userName, HttpContent content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/broadcasting/auth") { Content = content };
        request.Headers.Add("X-Test-User", userId);
        request.Headers.Add("X-Test-Name", userName);
        using var response = await http.SendAsync(request, Token).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var auth = doc.RootElement.GetProperty("auth").GetString()!;
        var channelData = doc.RootElement.TryGetProperty("channel_data", out var cd) ? cd.GetString() : null;
        return (auth, channelData);
    }

    private static Task SendJsonAsync(ClientWebSocket socket, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        return socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, Token);
    }

    private static async Task<JsonElement> ReceiveJsonAsync(ClientWebSocket socket)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var buffer = new byte[8192];
        using var stream = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(buffer.AsMemory(0, result.Count), timeout.Token).ConfigureAwait(false);
        }
        while (!result.EndOfMessage);

        using var doc = JsonDocument.Parse(stream.ToArray());
        return doc.RootElement.Clone();
    }

    private sealed class InMemoryBackplane : IBroadcastBackplane
    {
        private readonly List<Func<BroadcastBackplaneMessage, Task>> handlers = [];

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) =>
            DeliverRemoteAsync(message);

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
        {
            handlers.Add(handler);
            return Task.FromResult<IAsyncDisposable>(new Subscription(() => handlers.Remove(handler)));
        }

        public async Task DeliverRemoteAsync(BroadcastBackplaneMessage message)
        {
            foreach (var handler in handlers.ToArray())
                await handler(message).ConfigureAwait(false);
        }

        private sealed class Subscription(Action dispose) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}

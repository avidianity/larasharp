using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Tests.Support.Broadcasting;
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

        await using var app = BuildWebSocketHost(options, channels =>
        {
            channels.Channel("orders.{id}", (_, parameters) => parameters["id"] == "42");
            RegisterChatChannel(channels);
        }, backplane);
        app.MapGet("/socket-echo", (IBroadcaster broadcaster) => broadcaster.GetCurrentSocketId() ?? "none");

        var broadcaster = app.Services.GetRequiredService<IBroadcaster>();
        var hub = app.Services.GetRequiredService<BroadcastWebSocketHub>();
        await app.StartAsync(Token);
        var (baseAddress, wsUri) = GetServerEndpoints(app, "test-app-key");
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

        // 2. Wrong app key returns pusher:error (4001) and closes with close code 4001.
        using (var badSocket = new ClientWebSocket())
        {
            await badSocket.ConnectAsync(new Uri($"ws://{baseAddress.Host}:{baseAddress.Port}/app/wrong-key"), Token);
            var err = await ReceiveJsonAsync(badSocket);
            Assert.Equal("pusher:error", err.GetProperty("event").GetString());
            Assert.Contains("4001", err.GetProperty("data").GetString(), StringComparison.Ordinal);
            var badClose = await badSocket.ReceiveAsync(new byte[128], Token);
            Assert.Equal(WebSocketMessageType.Close, badClose.MessageType);
            Assert.Equal((WebSocketCloseStatus)4001, badClose.CloseStatus);
        }

        // Unsupported protocol version returns pusher:error (4007) and closes with close code 4007.
        using (var badProtoSocket = new ClientWebSocket())
        {
            await badProtoSocket.ConnectAsync(new Uri($"ws://{baseAddress.Host}:{baseAddress.Port}/app/test-app-key?protocol=4"), Token);
            var protoErr = await ReceiveJsonAsync(badProtoSocket);
            Assert.Equal("pusher:error", protoErr.GetProperty("event").GetString());
            Assert.Contains("4007", protoErr.GetProperty("data").GetString(), StringComparison.Ordinal);
            var protoClose = await badProtoSocket.ReceiveAsync(new byte[128], Token);
            Assert.Equal(WebSocketMessageType.Close, protoClose.MessageType);
            Assert.Equal((WebSocketCloseStatus)4007, protoClose.CloseStatus);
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

        // Signed presence channel with invalid channel_data returns pusher:error (4009) and pusher:subscription_error.
        var badPresenceSig = BroadcastSigning.Authorize("test-app-key", new("test-app-secret"), "presence-chat.bad", socketId1, "{bad");
        await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = new { channel = "presence-chat.bad", auth = badPresenceSig.Auth, channel_data = "{bad" } });
        Assert.Equal("pusher:error", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());
        var badPresenceSubErr = await ReceiveJsonAsync(ws1);
        Assert.Equal("pusher:subscription_error", badPresenceSubErr.GetProperty("event").GetString());
        Assert.Equal("presence-chat.bad", badPresenceSubErr.GetProperty("channel").GetString());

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
        var badPrivateSubErr = await ReceiveJsonAsync(ws1);
        Assert.Equal("pusher:subscription_error", badPrivateSubErr.GetProperty("event").GetString());
        Assert.Equal("private-orders.42", badPrivateSubErr.GetProperty("channel").GetString());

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

        // 6. Oversized message triggers pusher:error (4301) and 4301 close.
        var huge = new string('x', 5000);
        await SendJsonAsync(ws1, new { @event = "pusher:ping", data = new { huge } });
        var tooBig = await ReceiveJsonAsync(ws1);
        Assert.Equal("pusher:error", tooBig.GetProperty("event").GetString());
        Assert.Contains("4301", tooBig.GetProperty("data").GetString(), StringComparison.Ordinal);
        var closeFrame = await ws1.ReceiveAsync(new byte[128], Token);
        Assert.Equal(WebSocketMessageType.Close, closeFrame.MessageType);
        Assert.Equal((WebSocketCloseStatus)4301, closeFrame.CloseStatus);

        await app.StopAsync(Token);
    }

    [Fact]
    public async Task HostShutdownSends4200AndIdleTimeoutSends4201OverRealKestrel()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, """

            BROADCAST_CONNECTION=websocket
            BROADCAST_WEBSOCKET_KEY=shutdown-key
            BROADCAST_WEBSOCKET_SECRET=shutdown-secret
            """, Token);
        var options = ApplicationOptions.Load(fixture.PathName);

        await using var app = BuildWebSocketHost(options, RegisterChatChannel);
        var hub = app.Services.GetRequiredService<BroadcastWebSocketHub>();
        await app.StartAsync(Token);
        var (_, wsUri) = GetServerEndpoints(app, "shutdown-key");

        using var responsive = new ClientWebSocket();
        using var unresponsive = new ClientWebSocket();
        await responsive.ConnectAsync(wsUri, Token);
        await unresponsive.ConnectAsync(wsUri, Token);
        _ = ReadSocketId(await ReceiveJsonAsync(responsive));
        _ = ReadSocketId(await ReceiveJsonAsync(unresponsive));
        Assert.Equal(2, hub.ConnectedCount);

        var stopTask = app.StopAsync(Token);

        var closeResult = await responsive.ReceiveAsync(new byte[128], Token);
        Assert.Equal(WebSocketMessageType.Close, closeResult.MessageType);
        Assert.Equal((WebSocketCloseStatus)4200, closeResult.CloseStatus);
        await responsive.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ack", Token);

        // Unresponsive client never reads or answers Close; shutdown must still finish promptly.
        await stopTask.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(0, hub.ConnectedCount);

        // Idle timeout (4201) over real Kestrel.
        using var idleFixture = new Fixture();
        await File.AppendAllTextAsync(idleFixture.PathName, """

            BROADCAST_CONNECTION=websocket
            BROADCAST_WEBSOCKET_KEY=shutdown-key
            BROADCAST_WEBSOCKET_SECRET=shutdown-secret
            BROADCAST_WEBSOCKET_ACTIVITY_TIMEOUT=1
            BROADCAST_WEBSOCKET_PING_INTERVAL=1
            """, Token);
        var idleOptions = ApplicationOptions.Load(idleFixture.PathName);
        await using var idleApp = BuildWebSocketHost(idleOptions, _ => { });
        var idleHub = idleApp.Services.GetRequiredService<BroadcastWebSocketHub>();
        await idleApp.StartAsync(Token);
        try
        {
            var idleBase = new Uri(idleApp.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            using var idleClient = new ClientWebSocket();
            await idleClient.ConnectAsync(new Uri($"ws://{idleBase.Host}:{idleBase.Port}/app/shutdown-key"), Token);
            _ = ReadSocketId(await ReceiveJsonAsync(idleClient));

            var ping = await ReceiveJsonAsync(idleClient);
            Assert.Equal("pusher:ping", ping.GetProperty("event").GetString());

            var timeoutError = await ReceiveJsonAsync(idleClient);
            Assert.Equal("pusher:error", timeoutError.GetProperty("event").GetString());
            Assert.Contains("4201", timeoutError.GetProperty("data").GetString(), StringComparison.Ordinal);

            var idleClose = await idleClient.ReceiveAsync(new byte[128], Token);
            Assert.Equal(WebSocketMessageType.Close, idleClose.MessageType);
            Assert.Equal((WebSocketCloseStatus)4201, idleClose.CloseStatus);
            await idleClient.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ack", Token);

            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while (idleHub.ConnectedCount > 0 && DateTimeOffset.UtcNow < deadline)
                await Task.Delay(20, Token);
            Assert.Equal(0, idleHub.ConnectedCount);
        }
        finally
        {
            await idleApp.StopAsync(Token);
        }
    }

    [Fact]
    public async Task RejectsOversizedPresenceAuthAndEncryptedWhispersAndIncludesPresenceWhisperUserId()
    {
        var masterKey = Convert.ToBase64String(Enumerable.Range(10, 32).Select(static i => (byte)i).ToArray());
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, $"""

            BROADCAST_CONNECTION=websocket
            BROADCAST_WEBSOCKET_KEY=proto-key
            BROADCAST_WEBSOCKET_SECRET=proto-secret
            BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES=512
            BROADCAST_ENCRYPTION_MASTER_KEY={masterKey}
            """, Token);
        var options = ApplicationOptions.Load(fixture.PathName);
        var backplane = new InMemoryBackplane();

        await using var app = BuildWebSocketHost(options, channels =>
        {
            channels.Channel("vault.{id}", (_, _) => true);
            channels.Channel("chat.{room}", (user, _, _) => Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["user"] = user.Identity?.Name,
            }));
            channels.Channel("huge.{room}", (user, _, _) => Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["bio"] = new string('x', 600),
            }));
        }, backplane);
        await app.StartAsync(Token);
        try
        {
            var baseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            var wsUri = new Uri($"ws://{baseAddress.Host}:{baseAddress.Port}/app/proto-key");
            using var http = new HttpClient { BaseAddress = baseAddress };

            // 1. Oversized presence channel_data is rejected at /broadcasting/auth with 413.
            using var hugeReq = new HttpRequestMessage(HttpMethod.Post, "/broadcasting/auth")
            {
                Content = JsonContent.Create(new { channel_name = "presence-huge.1", socket_id = "12.34" }),
            };
            hugeReq.Headers.Add("X-Test-User", "u1");
            hugeReq.Headers.Add("X-Test-Name", "Alice");
            using var hugeRes = await http.SendAsync(hugeReq, Token);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, hugeRes.StatusCode);

            using var ws1 = new ClientWebSocket();
            using var ws2 = new ClientWebSocket();
            await ws1.ConnectAsync(wsUri, Token);
            await ws2.ConnectAsync(wsUri, Token);
            var socketId1 = ReadSocketId(await ReceiveJsonAsync(ws1));
            var socketId2 = ReadSocketId(await ReceiveJsonAsync(ws2));

            // 2. Whisper on private-encrypted channel is rejected with 4009 and never relayed.
            var encAuth1 = await AuthorizeJsonAsync(http, "u1", "Alice", "private-encrypted-vault.1", socketId1);
            var encAuth2 = await AuthorizeJsonAsync(http, "u2", "Bob", "private-encrypted-vault.1", socketId2);
            await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = new { channel = "private-encrypted-vault.1", auth = encAuth1.Auth } });
            await SendJsonAsync(ws2, new { @event = "pusher:subscribe", data = new { channel = "private-encrypted-vault.1", auth = encAuth2.Auth } });
            Assert.Equal("pusher_internal:subscription_succeeded", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());
            Assert.Equal("pusher_internal:subscription_succeeded", (await ReceiveJsonAsync(ws2)).GetProperty("event").GetString());

            await SendJsonAsync(ws1, new { @event = "client-typing", channel = "private-encrypted-vault.1", data = new { typing = true } });
            var encErr = await ReceiveJsonAsync(ws1);
            Assert.Equal("pusher:error", encErr.GetProperty("event").GetString());
            Assert.Contains("4009", encErr.GetProperty("data").GetString(), StringComparison.Ordinal);

            // 3. Presence whisper includes top-level user_id from authenticated member, ignoring spoofed client user_id.
            var presAuth1 = await AuthorizeJsonAsync(http, "u1", "Alice", "presence-chat.lobby", socketId1);
            var presAuth2 = await AuthorizeJsonAsync(http, "u2", "Bob", "presence-chat.lobby", socketId2);
            await SendJsonAsync(ws1, new { @event = "pusher:subscribe", data = new { channel = "presence-chat.lobby", auth = presAuth1.Auth, channel_data = presAuth1.ChannelData } });
            Assert.Equal("pusher_internal:subscription_succeeded", (await ReceiveJsonAsync(ws1)).GetProperty("event").GetString());
            await SendJsonAsync(ws2, new { @event = "pusher:subscribe", data = new { channel = "presence-chat.lobby", auth = presAuth2.Auth, channel_data = presAuth2.ChannelData } });
            Assert.Equal("pusher_internal:subscription_succeeded", (await ReceiveJsonAsync(ws2)).GetProperty("event").GetString());
            _ = await ReceiveJsonAsync(ws1); // member_added

            await SendJsonAsync(ws1, new { @event = "client-typing", channel = "presence-chat.lobby", user_id = "spoofed", data = new { typing = true } });
            var presWhisper = await ReceiveJsonAsync(ws2);
            Assert.Equal("client-typing", presWhisper.GetProperty("event").GetString());
            Assert.Equal("presence-chat.lobby", presWhisper.GetProperty("channel").GetString());
            Assert.Equal("u1", presWhisper.GetProperty("user_id").GetString());

            // Remote backplane whisper with UserId delivers top-level user_id.
            await backplane.DeliverRemoteAsync(new BroadcastBackplaneMessage("remote-node", ["presence-chat.lobby"], "client-typing", "{\"typing\":true}", null) { UserId = "u9" });
            var remoteWhisper = await ReceiveJsonAsync(ws2);
            Assert.Equal("client-typing", remoteWhisper.GetProperty("event").GetString());
            Assert.Equal("u9", remoteWhisper.GetProperty("user_id").GetString());
        }
        finally
        {
            await app.StopAsync(Token);
        }
    }

    [Fact]
    public async Task AuthEndpointAcceptsPresenceChannelDataAtExactLimitAndRejectsOneByteOver()
    {
        const string channelName = "presence-limit.1";
        const string socketId = "123456.1234567";
        const string appKey = "limit-key";
        var secret = new Larasharp.Framework.Support.Secret("limit-secret");

        // Compute exact JSON.stringify subscribe frame length for a quoted payload, then test exact limit and limit + 1.
        var exactPayload = new Dictionary<string, object?> { ["bio"] = "hello \"world\" \u2028 🚀 " + new string('a', 120) };
        var exactAuth = BroadcastSigning.Authorize(appKey, secret, channelName, socketId, new { user_id = "u1", user_info = exactPayload });
        var exactBytes = BroadcastProtocol.MeasureSubscribeFrameBytes(channelName, exactAuth.Auth, exactAuth.ChannelData);

        var overPayload = new Dictionary<string, object?> { ["bio"] = "hello \"world\" \u2028 🚀 " + new string('a', 121) };
        var overAuth = BroadcastSigning.Authorize(appKey, secret, channelName, socketId, new { user_id = "u1", user_info = overPayload });
        Assert.Equal(exactBytes + 1, BroadcastProtocol.MeasureSubscribeFrameBytes(channelName, overAuth.Auth, overAuth.ChannelData));

        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, $"""

            BROADCAST_CONNECTION=websocket
            BROADCAST_WEBSOCKET_KEY={appKey}
            BROADCAST_WEBSOCKET_SECRET=limit-secret
            BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES={exactBytes}
            """, Token);
        var options = ApplicationOptions.Load(fixture.PathName);

        await using var app = BuildWebSocketHost(options, channels =>
        {
            channels.Channel("limit.{room}", (user, parameters, _) =>
            {
                var extra = parameters["room"] == "1" ? 120 : 121;
                return Task.FromResult<object?>(new Dictionary<string, object?>
                {
                    ["bio"] = "hello \"world\" \u2028 🚀 " + new string('a', extra),
                });
            });
        });
        await app.StartAsync(Token);
        try
        {
            var (baseAddress, wsUri) = GetServerEndpoints(app, appKey);
            using var http = new HttpClient { BaseAddress = baseAddress };

            // Exactly at MaxMessageBytes -> 200 OK.
            using (var okReq = new HttpRequestMessage(HttpMethod.Post, "/broadcasting/auth")
            {
                Content = JsonContent.Create(new { channel_name = "presence-limit.1", socket_id = socketId }),
            })
            {
                okReq.Headers.Add("X-Test-User", "u1");
                using var okRes = await http.SendAsync(okReq, Token);
                Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            }

            // One byte over MaxMessageBytes -> 413 Payload Too Large.
            using (var overReq = new HttpRequestMessage(HttpMethod.Post, "/broadcasting/auth")
            {
                Content = JsonContent.Create(new { channel_name = "presence-limit.2", socket_id = socketId }),
            })
            {
                overReq.Headers.Add("X-Test-User", "u1");
                using var overRes = await http.SendAsync(overReq, Token);
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, overRes.StatusCode);
            }

            // Verify a real client can subscribe with the exact-limit auth payload formatted like JSON.stringify.
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(wsUri, Token);
            var liveSocketId = ReadSocketId(await ReceiveJsonAsync(ws));
            var liveAuth = await AuthorizeJsonAsync(http, "u1", "Alice", "presence-limit.1", liveSocketId);
            var jsSubscribeFrame = $"{{\"event\":\"pusher:subscribe\",\"data\":{{\"auth\":\"{liveAuth.Auth}\",\"channel_data\":\"{liveAuth.ChannelData!.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\",\"channel\":\"presence-limit.1\"}}}}";
            Assert.True(Encoding.UTF8.GetByteCount(jsSubscribeFrame) <= exactBytes);
            await ws.SendAsync(Encoding.UTF8.GetBytes(jsSubscribeFrame), WebSocketMessageType.Text, endOfMessage: true, Token);
            var subscribed = await ReceiveJsonAsync(ws);
            Assert.Equal("pusher_internal:subscription_succeeded", subscribed.GetProperty("event").GetString());
        }
        finally
        {
            await app.StopAsync(Token);
        }
    }

    [Fact]
    public async Task VeryLargeOversizedFrameDeliversCloseCode4301OverRealKestrel()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, """

            BROADCAST_CONNECTION=websocket
            BROADCAST_WEBSOCKET_KEY=bigframe-key
            BROADCAST_WEBSOCKET_SECRET=bigframe-secret
            BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES=4096
            """, Token);
        var options = ApplicationOptions.Load(fixture.PathName);

        await using var app = BuildWebSocketHost(options, _ => { });
        await app.StartAsync(Token);
        try
        {
            var (_, wsUri) = GetServerEndpoints(app, "bigframe-key");
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(wsUri, Token);
            _ = ReadSocketId(await ReceiveJsonAsync(ws));

            // Send a 5 MB single WebSocket message while reading server frames concurrently.
            var payloadBytes = new byte[5 * 1024 * 1024];
            Array.Fill(payloadBytes, (byte)'x');
            var receiveTask = Task.Run(async () =>
            {
                var err = await ReceiveJsonAsync(ws).ConfigureAwait(false);
                var close = await ws.ReceiveAsync(new byte[128], Token).ConfigureAwait(false);
                return (err, close);
            }, Token);

            try
            {
                await ws.SendAsync(payloadBytes, WebSocketMessageType.Text, endOfMessage: true, Token);
            }
            catch (WebSocketException)
            {
                // Server may finish closing before the full 5 MB send completes.
            }

            var (errorFrame, closeResult) = await receiveTask.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.Equal("pusher:error", errorFrame.GetProperty("event").GetString());
            Assert.Contains("4301", errorFrame.GetProperty("data").GetString(), StringComparison.Ordinal);
            Assert.Equal(WebSocketMessageType.Close, closeResult.MessageType);
            Assert.Equal((WebSocketCloseStatus)4301, closeResult.CloseStatus);
        }
        finally
        {
            await app.StopAsync(Token);
        }
    }

    private static (Uri BaseAddress, Uri WebSocketUri) GetServerEndpoints(WebApplication app, string appKey) =>
        BroadcastTestHost.GetServerEndpoints(app, appKey);

    private static void RegisterChatChannel(IBroadcastChannelRegistry channels) =>
        BroadcastTestHost.RegisterChatChannel(channels);

    private static WebApplication BuildWebSocketHost(
        ApplicationOptions options,
        Action<IBroadcastChannelRegistry> configureChannels,
        IBroadcastBackplane? backplane = null) =>
        BroadcastTestHost.BuildWebSocketHost(options, configureChannels, backplane);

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

    private static string ReadSocketId(JsonElement established) => BroadcastTestHost.ReadSocketId(established);

    private static Task<(string Auth, string? ChannelData)> AuthorizeFormAsync(
        HttpClient http, string userId, string userName, string channel, string socketId) =>
        BroadcastTestHost.AuthorizeFormAsync(http, userId, userName, channel, socketId, Token);

    private static Task<(string Auth, string? ChannelData)> AuthorizeJsonAsync(
        HttpClient http, string userId, string userName, string channel, string socketId) =>
        BroadcastTestHost.AuthorizeJsonAsync(http, userId, userName, channel, socketId, Token);

    private static Task SendJsonAsync(ClientWebSocket socket, object payload) =>
        BroadcastTestHost.SendJsonAsync(socket, payload, Token);

    private static Task<JsonElement> ReceiveJsonAsync(ClientWebSocket socket) =>
        BroadcastTestHost.ReceiveJsonAsync(socket, Token);

    private sealed class InMemoryBackplane : IBroadcastBackplane
    {
        private readonly ConcurrentDictionary<Guid, Func<BroadcastBackplaneMessage, Task>> handlers = new();

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) =>
            DeliverRemoteAsync(message);

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
        {
            var id = Guid.NewGuid();
            handlers[id] = handler;
            return Task.FromResult<IAsyncDisposable>(new Subscription(() => handlers.TryRemove(id, out _)));
        }

        public async Task DeliverRemoteAsync(BroadcastBackplaneMessage message)
        {
            foreach (var handler in handlers.Values)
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

using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastSecurityAndHubTests
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static Secret TestMasterKey => new(Convert.ToBase64String(Enumerable.Range(10, 32).Select(i => (byte)i).ToArray()));

    [Theory]
    [InlineData("123.456:private-admin")]
    [InlineData("123.456\n")]
    [InlineData("123.456 ")]
    [InlineData("abc.def")]
    [InlineData("123")]
    [InlineData("123.")]
    [InlineData(".456")]
    public void RejectsMalformedSocketIdsAndChannelNamesAndUnexpectedChannelData(string badSocketId)
    {
        const string privateChannel = "private-orders.1";
        var secret = new Secret("app-secret");
        Assert.False(BroadcastSigning.IsValidSocketId(null));
        Assert.False(BroadcastSigning.IsValidSocketId(badSocketId));
        Assert.Throws<ArgumentException>(() => BroadcastSigning.Authorize("key", secret, privateChannel, badSocketId));
        Assert.False(BroadcastSigning.VerifyChannelAuth("key", secret, privateChannel, badSocketId, "key:abc"));

        Assert.False(BroadcastSigning.IsValidChannelName("private-a:b"));
        Assert.False(BroadcastSigning.IsValidChannelName("private-a\nb"));
        Assert.False(BroadcastSigning.IsValidChannelName("private-a\u007fb"));
        Assert.False(BroadcastSigning.IsValidChannelName("private-bad space"));
        Assert.False(BroadcastSigning.IsValidChannelName("private-bad/slash"));
        Assert.False(BroadcastSigning.IsValidChannelName("private-bad$dollar"));
        Assert.False(BroadcastSigning.IsValidChannelName(new string('a', 165)));
        Assert.True(BroadcastSigning.IsValidChannelName(new string('a', 164)));
        Assert.True(BroadcastSigning.IsValidChannelName("private-a_b-c=d@e,f.g;h"));
        Assert.Throws<ArgumentException>(() => BroadcastSigning.Authorize("key", secret, "private-a:b", "12.34"));
        Assert.False(BroadcastSigning.VerifyChannelAuth("key", secret, "private-a:b", "12.34", "key:abc"));

        // Non-empty channel_data is rejected on non-presence channels.
        Assert.Throws<ArgumentException>(() =>
            BroadcastSigning.Authorize("key", secret, privateChannel, "12.34", new { user_id = "1" }));
        var validPrivate = BroadcastSigning.Authorize("key", secret, privateChannel, "12.34");
        Assert.False(BroadcastSigning.VerifyChannelAuth("key", secret, privateChannel, "12.34", validPrivate.Auth, "{\"user_id\":\"1\"}"));
    }

    [Fact]
    public async Task EncryptedPrivateChannelsDerivePerChannelKeysEncryptPayloadsAndRejectMissingMasterKey()
    {
        const string vaultChannelA = "private-encrypted-vault.1";
        const string vaultChannelB = "private-encrypted-vault.2";
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "k", Secret = new("s") });
        await using var hubLifetime = hub.ConfigureAwait(false);
        var unconfiguredDriver = new WebSocketBroadcastDriver(hub, new WebSocketBroadcastOptions { Key = "k", Secret = new("s") });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unconfiguredDriver.AuthorizeAsync(vaultChannelA, "1.2", null, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unconfiguredDriver.BroadcastAsync([vaultChannelA], "SecretEvent", new Dictionary<string, object?> { ["k"] = "v" }, null, Token));

        var masterKey = TestMasterKey;
        var driver = new WebSocketBroadcastDriver(hub, new WebSocketBroadcastOptions { Key = "k", Secret = new("s") }, masterKey);
        var authA = await driver.AuthorizeAsync(vaultChannelA, "1.2", null, Token);
        var authB = await driver.AuthorizeAsync(vaultChannelB, "1.2", null, Token);

        Assert.NotNull(authA.SharedSecret);
        Assert.NotNull(authB.SharedSecret);
        Assert.NotEqual(authA.SharedSecret, authB.SharedSecret);
        await driver.BroadcastAsync([vaultChannelA], "SecretEvent", new Dictionary<string, object?> { ["k"] = "v" }, null, Token);

        var encrypted = BroadcastSigning.EncryptPayload(masterKey, vaultChannelA, "{\"secret\":\"top-secret-payload-value\",\"unicode\":\"héllo 世界 🚀\"}");
        Assert.DoesNotContain("top-secret-payload-value", encrypted, StringComparison.Ordinal);
        Assert.Equal("{\"secret\":\"top-secret-payload-value\",\"unicode\":\"héllo 世界 🚀\"}", BroadcastSigning.DecryptPayload(authA.SharedSecret, vaultChannelA, encrypted));

        // Verify exact tweetnacl secretbox + Pusher SHA-256 shared secret derivation vector.
        var expectedSharedSecret = Convert.ToBase64String(
        [
            0xAD, 0xB7, 0x0F, 0x76, 0x0B, 0xB3, 0x96, 0x55, 0x42, 0x76, 0x68, 0xA4, 0x22, 0x08, 0x53, 0x81,
            0xFE, 0x7C, 0x54, 0x4B, 0x4D, 0x17, 0x66, 0x11, 0x90, 0xA4, 0x59, 0xD6, 0x21, 0x40, 0xC7, 0x71,
        ]);
        const string vectorNonce = "ZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXp7";
        const string vectorPlaintext = "{\"message\":\"héllo 世界 🚀\"}";
        const string vectorCiphertext = "jd1ESGejkE2KYGxkvSvjktuSGi1fXwPnLf/Z4HnmQa4s/bUERB3eGojaHe10XRXd";
        Assert.Equal(expectedSharedSecret, authA.SharedSecret);

        var derivedBytes = BroadcastSigning.DeriveSharedSecretBytes(masterKey, vaultChannelA);
        var deterministicEnvelope = BroadcastSigning.EncryptPayloadWithNonce(derivedBytes, Convert.FromBase64String(vectorNonce), vectorPlaintext);
        using (var vecDoc = JsonDocument.Parse(deterministicEnvelope))
        {
            Assert.Equal(vectorNonce, vecDoc.RootElement.GetProperty("nonce").GetString());
            Assert.Equal(vectorCiphertext, vecDoc.RootElement.GetProperty("ciphertext").GetString());
        }
        Assert.Equal(vectorPlaintext, BroadcastSigning.DecryptPayload(expectedSharedSecret, vaultChannelA, deterministicEnvelope));

        // Empty plaintext secretbox round-trip succeeds.
        var emptyEncrypted = BroadcastSigning.EncryptPayload(masterKey, vaultChannelA, string.Empty);
        Assert.Equal(string.Empty, BroadcastSigning.DecryptPayload(authA.SharedSecret, vaultChannelA, emptyEncrypted));

        // Wrong channel key or tampered tag fails authenticated decryption.
        Assert.ThrowsAny<CryptographicException>(() =>
            BroadcastSigning.DecryptPayload(authB.SharedSecret, vaultChannelB, encrypted));
        var tamperedBytes = Convert.FromBase64String(vectorCiphertext);
        tamperedBytes[0] ^= 0xFF;
        var tamperedEnvelope = JsonSerializer.Serialize(new { nonce = vectorNonce, ciphertext = Convert.ToBase64String(tamperedBytes) });
        Assert.Throws<CryptographicException>(() =>
            BroadcastSigning.DecryptPayload(expectedSharedSecret, vaultChannelA, tamperedEnvelope));
        Assert.Throws<CryptographicException>(() =>
            BroadcastSigning.DecryptPayload(authA.SharedSecret, vaultChannelA, "{\"nonce\":\"x\"}"));
        Assert.Throws<CryptographicException>(() =>
            BroadcastSigning.DecryptPayload(authA.SharedSecret, vaultChannelA,
                JsonSerializer.Serialize(new { nonce = Convert.ToBase64String(new byte[24]), ciphertext = Convert.ToBase64String(new byte[4]) })));
        Assert.Throws<ArgumentException>(() =>
            BroadcastSigning.DecryptPayload(authA.SharedSecret, vaultChannelA,
                JsonSerializer.Serialize(new { nonce = Convert.ToBase64String(new byte[12]), ciphertext = Convert.ToBase64String(new byte[32]) })));
        Assert.Throws<ArgumentException>(() =>
            BroadcastSigning.DecryptPayload("not-base64!", vaultChannelA, encrypted));
        Assert.Throws<ArgumentException>(() =>
            BroadcastSigning.DecryptPayload(Convert.ToBase64String(new byte[16]), vaultChannelA, encrypted));
    }

    [Fact]
    public async Task WebSocketHubHandlesAbruptDisconnectsLazyBackplaneNonBlockingFanOutAndConcurrentSubscribes()
    {
        var backplane = new CountingBackplane();
        var options = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret"), MaxMessageBytes = 128 };
        var hub = new BroadcastWebSocketHub(options, backplane);
        await using var hubLifetime = hub.ConfigureAwait(false);

        // Hosted service startup must NOT eagerly open a backplane subscription.
        var hosted = new BroadcastBackplaneHostedService(hub);
        await hosted.StartAsync(Token);
        Assert.Equal(0, backplane.SubscribeCalls);

        // Slow client blocks inside SendAsync; fast client must still receive broadcast without head-of-line blocking.
        var slowSendEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSlowSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowSocket = new ScriptedWebSocket(
            incoming: [SubscribeMessage("news")],
            onSend: async text =>
            {
                if (text.Contains("BreakingNews", StringComparison.Ordinal))
                {
                    slowSendEntered.TrySetResult();
                    await releaseSlowSend.Task.WaitAsync(Token).ConfigureAwait(false);
                }
            });
        var fastReceivedEvent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastSubscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowSubscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastSocket = new ScriptedWebSocket(
            incoming: [SubscribeMessage("news")],
            onSend: text =>
            {
                if (text.Contains("subscription_succeeded", StringComparison.Ordinal))
                    fastSubscribed.TrySetResult();
                if (text.Contains("BreakingNews", StringComparison.Ordinal))
                    fastReceivedEvent.TrySetResult(text);
                return Task.CompletedTask;
            });
        slowSocket.OnSendObserved = text =>
        {
            if (text.Contains("subscription_succeeded", StringComparison.Ordinal))
                slowSubscribed.TrySetResult();
        };

        try
        {
            var slowConn = hub.HandleConnectionAsync(slowSocket, "app-key", Token);
            var fastConn = hub.HandleConnectionAsync(fastSocket, "app-key", Token);
            await Task.WhenAll(slowSubscribed.Task, fastSubscribed.Task).WaitAsync(OperationTimeout, Token);

            // First WS connection lazily subscribed exactly once.
            Assert.Equal(1, backplane.SubscribeCalls);

            await hub.BroadcastAsync(["news"], "BreakingNews", "{\"ok\":true}", null, Token);
            await slowSendEntered.Task.WaitAsync(OperationTimeout, Token);
            var fastPayload = await fastReceivedEvent.Task.WaitAsync(OperationTimeout, Token);
            Assert.Contains("BreakingNews", fastPayload, StringComparison.Ordinal);

            // Release slow socket and abruptly disconnect both via WebSocketException - must exit cleanly without throwing.
            releaseSlowSend.TrySetResult();
            slowSocket.AbortWithWebSocketException();
            fastSocket.AbortWithWebSocketException();
            await Task.WhenAll(slowConn, fastConn).WaitAsync(OperationTimeout, Token);
            Assert.Equal(0, hub.ConnectedCount);
            Assert.False(slowSocket.HadConcurrentSend);
            Assert.False(fastSocket.HadConcurrentSend);
        }
        finally
        {
            slowSocket.Dispose();
            fastSocket.Dispose();
        }

        // Reject channel_data on non-presence subscribe frames and oversized close through sendLock.
        var errorReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var checkSocket = new ScriptedWebSocket(
            incoming:
            [
                JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "news", channel_data = "{\"user_id\":\"1\"}" } }),
                new string('z', 256),
            ],
            onSend: text =>
            {
                if (text.Contains("Channel data is only allowed", StringComparison.Ordinal))
                    errorReceived.TrySetResult(text);
                return Task.CompletedTask;
            });
        await hub.HandleConnectionAsync(checkSocket, "app-key", Token);
        Assert.Contains("4009", await errorReceived.Task.WaitAsync(OperationTimeout, Token), StringComparison.Ordinal);
        Assert.False(checkSocket.HadConcurrentSend);

        // Connection cancellation sends 4200 (Server shutting down), and unregistered close/error paths exit cleanly.
        using var cancelCts = new CancellationTokenSource();
        using var cancelSocket = new ScriptedWebSocket(incoming: [], onSend: _ => cancelCts.CancelAsync());
        await hub.HandleConnectionAsync(cancelSocket, "app-key", cancelCts.Token);
        Assert.Equal((WebSocketCloseStatus)4200, cancelSocket.LastCloseStatus);

        using var badProtocolSocket = new ScriptedWebSocket(incoming: [], onSend: _ => Task.CompletedTask);
        await hub.HandleConnectionAsync(badProtocolSocket, "app-key", "4", Token);
        Assert.Equal((WebSocketCloseStatus)4007, badProtocolSocket.LastCloseStatus);

        using var closeReceivedSocket = new ScriptedWebSocket(incoming: [], onSend: _ => Task.CompletedTask, initialState: WebSocketState.CloseReceived);
        await hub.HandleConnectionAsync(closeReceivedSocket, "wrong-key", Token);
        Assert.Equal((WebSocketCloseStatus)4001, closeReceivedSocket.LastCloseStatus);

        using var throwingSocket = new ScriptedWebSocket(incoming: [], onSend: _ => throw new WebSocketException("broken pipe"));
        await hub.HandleConnectionAsync(throwingSocket, "wrong-key", Token);

        using var connCloseReceived = new ScriptedWebSocket(incoming: [], onSend: _ => throw new WebSocketException("broken pipe"), initialState: WebSocketState.CloseReceived);
        using (var conn = new BroadcastClientConnection("9.1", connCloseReceived))
        {
            conn.EnqueueText("ignored-when-not-open");
            await conn.SendAndCloseAsync("{}", WebSocketCloseStatus.NormalClosure, "bye", Token);
            await conn.CloseQuietlyAsync(WebSocketCloseStatus.NormalClosure, "bye", Token);
        }

        using var connOpenThrow = new ScriptedWebSocket(incoming: [], onSend: _ => throw new WebSocketException("send failed"));
        var disposedConn = new BroadcastClientConnection("9.2", connOpenThrow);
        await disposedConn.SendTextAsync("{}", Token);
        using var sendCancel = new CancellationTokenSource();
        var loopTask = disposedConn.RunSendLoopAsync(sendCancel.Token);
        await sendCancel.CancelAsync();
        await loopTask.ConfigureAwait(true);
        disposedConn.Dispose();
        disposedConn.EnqueueText("after-dispose");
        await disposedConn.SendAndCloseAsync("{}", WebSocketCloseStatus.NormalClosure, "bye", Token);
        await disposedConn.CloseQuietlyAsync(WebSocketCloseStatus.NormalClosure, "bye", Token);
    }

    [Fact]
    public async Task AuthEndpointEnforcesThrottlingRejectsInvalidSocketAndMalformedFormBodies()
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(MessageCatalog.Load(fixture.Root));
        new FoundationServiceProvider().Register(builder.Services);
        new HttpServiceProvider(http => http.RateLimits[HttpOptions.DefaultLimiter] = 3).Register(builder.Services);
        HttpServiceProvider.RegisterPreflight(builder.Services);
        new BroadcastingServiceProvider().Register(builder.Services);

        await using var app = builder.Build();
        app.UseHttpFramework(endpoints => endpoints.MapBroadcastingAuth());
        await app.StartAsync(Token);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        // 1. Colon-injected socket_id -> 400 Bad Request.
        using (var injected = await client.PostAsJsonAsync("/broadcasting/auth", new { channel_name = "private-orders.1", socket_id = "12.34:private-admin" }, Token))
            Assert.Equal(HttpStatusCode.BadRequest, injected.StatusCode);

        // 2. Malformed multipart form body -> 400 Bad Request (NOT 500).
        using var malformedForm = new StringContent("not-a-valid-multipart-body", Encoding.UTF8, "multipart/form-data");
        using (var badFormRes = await client.PostAsync(new Uri("/broadcasting/auth", UriKind.Relative), malformedForm, Token))
            Assert.Equal(HttpStatusCode.BadRequest, badFormRes.StatusCode);

        // 3. Invalid channel name with colon -> 400 Bad Request.
        using (var badChannel = await client.PostAsJsonAsync("/broadcasting/auth", new { channel_name = "private-bad:chan", socket_id = "12.34" }, Token))
            Assert.Equal(HttpStatusCode.BadRequest, badChannel.StatusCode);

        // 4. Fourth request within limit=3 triggers 429 Too Many Requests (proves [DisableThrottle] is removed).
        using (var throttled = await client.PostAsJsonAsync("/broadcasting/auth", new { channel_name = "private-orders.1", socket_id = "12.34" }, Token))
            Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);

        await app.StopAsync(Token);
    }

    [Fact]
    public async Task WebSocketHubSurvivesBackplanePublishFailureAndFansOutPresenceEvents()
    {
        var failingBackplane = new FailingPublishBackplane();
        var options = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hub = new BroadcastWebSocketHub(options, failingBackplane);
        await using var hubLifetime = hub.ConfigureAwait(false);

        var connectedSocketId = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pongReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscribedPrivate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscribedPresence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var socket = new InteractiveWebSocket(text =>
        {
            using var doc = JsonDocument.Parse(text);
            var ev = doc.RootElement.GetProperty("event").GetString();
            if (ev == "pusher:pong")
            {
                pongReceived.TrySetResult();
                return Task.CompletedTask;
            }
            if (ev == "pusher_internal:subscription_succeeded")
            {
                var ch = doc.RootElement.GetProperty("channel").GetString();
                if (ch == "private-room.1")
                    subscribedPrivate.TrySetResult();
                else if (ch == "presence-room.1")
                    subscribedPresence.TrySetResult();
                return Task.CompletedTask;
            }
            return CreateFrameObserver(connectedSocketId, subscribedPrivate)(text);
        });

        try
        {
            var connTask = hub.HandleConnectionAsync(socket, "app-key", Token);
            var socketId = await connectedSocketId.Task.WaitAsync(OperationTimeout, Token);

            // Subscribe to private channel and send whisper while backplane publish throws; connection must stay alive.
            var privAuth = BroadcastSigning.Authorize("app-key", new("app-secret"), "private-room.1", socketId);
            socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "private-room.1", auth = privAuth.Auth } }));
            await subscribedPrivate.Task.WaitAsync(OperationTimeout, Token);

            socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "client-typing", channel = "private-room.1", data = new { typing = true } }));
            socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:ping", data = new { } }));
            await pongReceived.Task.WaitAsync(OperationTimeout, Token);
            await failingBackplane.PublishAttempted.Task.WaitAsync(OperationTimeout, Token);
            Assert.Equal(1, hub.ConnectedCount);
            Assert.True(failingBackplane.PublishAttempts >= 1);

            // Enable publishing and verify presence member_added & member_removed fan out to backplane.
            failingBackplane.ShouldFailPublish = false;
            var presAuth = BroadcastSigning.Authorize("app-key", new("app-secret"), "presence-room.1", socketId, new { user_id = "u1", user_info = new { name = "Alice" } });
            socket.EnqueueIncoming(JsonSerializer.Serialize(new
            {
                @event = "pusher:subscribe",
                data = new { channel = "presence-room.1", auth = presAuth.Auth, channel_data = presAuth.ChannelData },
            }));
            await subscribedPresence.Task.WaitAsync(OperationTimeout, Token);
            var addedMsg = await failingBackplane.MemberAddedPublished.Task.WaitAsync(OperationTimeout, Token);
            Assert.Equal(BroadcastPresenceProtocol.EventDelta, addedMsg.EventName);

            socket.AbortWithWebSocketException();
            await connTask.WaitAsync(OperationTimeout, Token);
            var removedMsg = await failingBackplane.MemberRemovedPublished.Task.WaitAsync(OperationTimeout, Token);
            Assert.Equal(BroadcastPresenceProtocol.EventDelta, removedMsg.EventName);
        }
        finally
        {
            socket.Dispose();
        }
    }

    [Fact]
    public async Task WebSocketHubEnforcesMaxChannelsAndIdlePingTimeoutDeterministically()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var options = new WebSocketBroadcastOptions
        {
            Key = "app-key",
            Secret = new("app-secret"),
            MaxChannelsPerConnection = 2,
            ActivityTimeout = TimeSpan.FromSeconds(30),
            PingInterval = TimeSpan.FromSeconds(10),
        };
        var hub = new BroadcastWebSocketHub(options, backplane: null, timeProvider: clock);
        await using var hubLifetime = hub.ConfigureAwait(false);

        // 1. Max channels per connection: 2 succeed, 3rd returns 4301, re-subscribe to existing channel succeeds.
        var established = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subCount = 0;
        var limitError = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverPing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var idleError = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var silentSocket = new InteractiveWebSocket(text =>
        {
            using var doc = JsonDocument.Parse(text);
            var ev = doc.RootElement.GetProperty("event").GetString();
            if (ev == "pusher:connection_established")
                established.TrySetResult();
            else if (ev == "pusher_internal:subscription_succeeded")
                Interlocked.Increment(ref subCount);
            else if (ev == "pusher:ping")
                serverPing.TrySetResult();
            else if (ev == "pusher:error")
            {
                var data = doc.RootElement.GetProperty("data").GetString() ?? "";
                if (data.Contains("4301", StringComparison.Ordinal))
                    limitError.TrySetResult(data);
                else if (data.Contains("4201", StringComparison.Ordinal))
                    idleError.TrySetResult(data);
            }
            return Task.CompletedTask;
        });

        try
        {
            var connTask = hub.HandleConnectionAsync(silentSocket, "app-key", Token);
            await established.Task.WaitAsync(OperationTimeout, Token);

            silentSocket.EnqueueIncoming(SubscribeMessage("chan-1"));
            silentSocket.EnqueueIncoming(SubscribeMessage("chan-2"));
            silentSocket.EnqueueIncoming(SubscribeMessage("chan-3"));
            var limitMsg = await limitError.Task.WaitAsync(OperationTimeout, Token);
            Assert.Contains("4301", limitMsg, StringComparison.Ordinal);
            Assert.Equal(2, Volatile.Read(ref subCount));

            // Advance clock past ActivityTimeout -> server sends pusher:ping.
            clock.Advance(options.ActivityTimeout);
            await serverPing.Task.WaitAsync(OperationTimeout, Token);

            // Client remains silent past PingInterval -> server sends 4201 and disconnects with close code 4201.
            await AdvanceUntilAsync(clock, TimeSpan.FromMilliseconds(500), idleError.Task, Token);
            var timeoutMsg = await idleError.Task.ConfigureAwait(true);
            Assert.Contains("4201", timeoutMsg, StringComparison.Ordinal);
            await connTask.WaitAsync(OperationTimeout, Token);
            Assert.Equal((WebSocketCloseStatus)4201, silentSocket.LastCloseStatus);
            Assert.Equal(0, hub.ConnectedCount);
        }
        finally
        {
            silentSocket.Dispose();
        }

        // 2. Client responding with pusher:pong stays connected past ActivityTimeout + PingInterval.
        var activeEstablished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activePing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activePong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeSocket = new InteractiveWebSocket(text =>
        {
            using var doc = JsonDocument.Parse(text);
            var ev = doc.RootElement.GetProperty("event").GetString();
            if (ev == "pusher:connection_established")
                activeEstablished.TrySetResult();
            else if (ev == "pusher:ping")
                activePing.TrySetResult();
            else if (ev == "pusher:pong")
                activePong.TrySetResult();
            return Task.CompletedTask;
        });

        try
        {
            var activeConn = hub.HandleConnectionAsync(activeSocket, "app-key", Token);
            await activeEstablished.Task.WaitAsync(OperationTimeout, Token);

            clock.Advance(options.ActivityTimeout);
            await activePing.Task.WaitAsync(OperationTimeout, Token);

            activeSocket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:pong", data = new { } }));
            activeSocket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:ping", data = new { } }));
            await activePong.Task.WaitAsync(OperationTimeout, Token);

            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.Equal(1, hub.ConnectedCount);
            Assert.False(activeConn.IsCompleted);

            activeSocket.AbortWithWebSocketException();
            await activeConn.WaitAsync(OperationTimeout, Token);
            Assert.Equal(0, hub.ConnectedCount);
        }
        finally
        {
            activeSocket.Dispose();
        }
    }

    [Fact]
    public async Task BackplaneCoordinatorAndHubSurviveSubscriptionDisposeFailure()
    {
        var backplane = new ThrowingDisposeBackplane();
        var coordinator = new BroadcastBackplaneCoordinator(backplane, _ => Task.CompletedTask, logger: null);
        await coordinator.StartAsync(Token);
        await coordinator.DisposeAsync();
        Assert.Equal(1, backplane.DisposeAttempts);

        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane);
        await hub.StartBackplaneAsync(Token);
        await hub.BroadcastAsync(["news"], "Updated", "{}", null, Token);
        await hub.DisposeAsync();
        Assert.Equal(2, backplane.DisposeAttempts);
    }

    [Fact]
    public async Task SlowPeerDuringShutdownCleansUpConnectionAndPresenceUnconditionally()
    {
        var options = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hub = new BroadcastWebSocketHub(options);
        await using var hubLifetime = hub.ConfigureAwait(false);

        var slowSocketIdTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowSubscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peerSocketIdTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var peerSubscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var memberRemoved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var slowSocket = new InteractiveWebSocket(
            CreateFrameObserver(slowSocketIdTcs, slowSubscribed),
            hangOnClose: true);
        var peerSocket = new InteractiveWebSocket(
            CreateFrameObserver(peerSocketIdTcs, peerSubscribed, memberRemoved));

        try
        {
            using var slowCts = new CancellationTokenSource();
            var slowTask = hub.HandleConnectionAsync(slowSocket, "app-key", slowCts.Token);
            var peerTask = hub.HandleConnectionAsync(peerSocket, "app-key", Token);

            var slowSocketId = await slowSocketIdTcs.Task.WaitAsync(OperationTimeout, Token);
            var peerSocketId = await peerSocketIdTcs.Task.WaitAsync(OperationTimeout, Token);

            var slowAuth = BroadcastSigning.Authorize("app-key", new("app-secret"), "presence-chat.1", slowSocketId, new { user_id = "slow-user", user_info = new { name = "Slow" } });
            var peerAuth = BroadcastSigning.Authorize("app-key", new("app-secret"), "presence-chat.1", peerSocketId, new { user_id = "peer-user", user_info = new { name = "Peer" } });

            slowSocket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "presence-chat.1", auth = slowAuth.Auth, channel_data = slowAuth.ChannelData } }));
            peerSocket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "presence-chat.1", auth = peerAuth.Auth, channel_data = peerAuth.ChannelData } }));
            await Task.WhenAll(slowSubscribed.Task, peerSubscribed.Task).WaitAsync(OperationTimeout, Token);
            Assert.Equal(2, hub.ConnectedCount);

            // Trigger shutdown on slow peer; CloseAsync/CloseOutputAsync hangs until cancelled.
            await slowCts.CancelAsync();
            await slowTask.WaitAsync(OperationTimeout, Token);

            Assert.True(slowSocket.WasAborted);
            Assert.Equal(1, hub.ConnectedCount);
            var removedPayload = await memberRemoved.Task.WaitAsync(OperationTimeout, Token);
            Assert.Contains("slow-user", removedPayload, StringComparison.Ordinal);

            peerSocket.AbortWithWebSocketException();
            await peerTask.WaitAsync(OperationTimeout, Token);
            Assert.Equal(0, hub.ConnectedCount);
        }
        finally
        {
            slowSocket.Dispose();
            peerSocket.Dispose();
        }
    }

    private static Func<string, Task> CreateFrameObserver(
        TaskCompletionSource<string> socketIdTcs,
        TaskCompletionSource subscribedTcs,
        TaskCompletionSource<string>? memberRemovedTcs = null) => text =>
    {
        using var doc = JsonDocument.Parse(text);
        var ev = doc.RootElement.GetProperty("event").GetString();
        if (ev == "pusher:connection_established")
        {
            using var inner = JsonDocument.Parse(doc.RootElement.GetProperty("data").GetString()!);
            socketIdTcs.TrySetResult(inner.RootElement.GetProperty("socket_id").GetString()!);
        }
        else if (ev == "pusher_internal:subscription_succeeded")
        {
            subscribedTcs.TrySetResult();
        }
        else if (ev == "pusher_internal:member_removed")
        {
            memberRemovedTcs?.TrySetResult(doc.RootElement.GetProperty("data").GetString()!);
        }
        return Task.CompletedTask;
    };

    private static async Task AdvanceUntilAsync(Clock clock, TimeSpan step, Task target, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + OperationTimeout;
        while (!target.IsCompleted && DateTimeOffset.UtcNow < deadline)
        {
            clock.Advance(step);
            await Task.WhenAny(target, Task.Delay(10, cancellationToken)).ConfigureAwait(false);
        }
        await target.WaitAsync(OperationTimeout, cancellationToken).ConfigureAwait(false);
    }

    private sealed class ThrowingDisposeBackplane : IBroadcastBackplane
    {
        private int disposeAttempts;
        public int DisposeAttempts => Volatile.Read(ref disposeAttempts);

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(new ThrowingDisposable(this));

        private sealed class ThrowingDisposable(ThrowingDisposeBackplane owner) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                Interlocked.Increment(ref owner.disposeAttempts);
                return ValueTask.FromException(new IOException("Backplane subscription already disposed."));
            }
        }
    }

    private sealed class FailingPublishBackplane : IBroadcastBackplane
    {
        public bool ShouldFailPublish { get; set; } = true;
        public int PublishAttempts { get; private set; }
        public TaskCompletionSource PublishAttempted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<BroadcastBackplaneMessage> MemberAddedPublished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<BroadcastBackplaneMessage> MemberRemovedPublished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default)
        {
            PublishAttempts++;
            PublishAttempted.TrySetResult();
            if (ShouldFailPublish)
                throw new InvalidOperationException("Backplane publish failed.");
            if (message.EventName == BroadcastPresenceProtocol.EventDelta
                && BroadcastPresenceProtocol.TryParseDelta(message.DataJson, out _, out var changes))
            {
                if (changes.Any(c => c.Channel == "presence-room.1" && c.Member is not null))
                    MemberAddedPublished.TrySetResult(message);
                if (changes.Any(c => c.Channel == "presence-room.1" && c.Member is null))
                    MemberRemovedPublished.TrySetResult(message);
            }
            return Task.CompletedTask;
        }

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(new NoopDisposable());

        private sealed class NoopDisposable : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class InteractiveWebSocket(Func<string, Task> onSend, bool hangOnClose = false) : WebSocket
    {
        private readonly System.Threading.Channels.Channel<string?> incoming = System.Threading.Channels.Channel.CreateUnbounded<string?>();
        private WebSocketState state = WebSocketState.Open;

        public bool WasAborted { get; private set; }
        public WebSocketCloseStatus? LastCloseStatus { get; private set; }
        public override WebSocketCloseStatus? CloseStatus => LastCloseStatus;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => state;
        public override string? SubProtocol => null;

        public void EnqueueIncoming(string message) => incoming.Writer.TryWrite(message);

        public void AbortWithWebSocketException()
        {
            WasAborted = true;
            state = WebSocketState.Aborted;
            incoming.Writer.TryWrite(null);
        }

        public override void Abort() => AbortWithWebSocketException();

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            if (hangOnClose)
                return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            LastCloseStatus = closeStatus;
            state = WebSocketState.Closed;
            incoming.Writer.TryComplete();
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            if (hangOnClose)
                return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            LastCloseStatus = closeStatus;
            state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose() => incoming.Writer.TryComplete();

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            var next = await incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (next is null)
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "Aborted.");
            var bytes = Encoding.UTF8.GetBytes(next);
            bytes.CopyTo(buffer.AsSpan());
            return new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, endOfMessage: true);
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            var text = Encoding.UTF8.GetString(buffer.Array!, buffer.Offset, buffer.Count);
            return onSend(text);
        }
    }

    private static string SubscribeMessage(string channel) =>
        JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel } });

    private sealed class CountingBackplane : IBroadcastBackplane
    {
        private int subscribeCalls;
        public int SubscribeCalls => Volatile.Read(ref subscribeCalls);

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref subscribeCalls);
            return Task.FromResult<IAsyncDisposable>(new NoopDisposable());
        }

        private sealed class NoopDisposable : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class ScriptedWebSocket : WebSocket
    {
        private readonly Queue<string> incoming;
        private readonly Func<string, Task> onSend;
        private readonly TaskCompletionSource abortSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ReadOnlyMemory<byte> pendingMessage;
        private WebSocketState state = WebSocketState.Open;
        private int activeSends;

        public ScriptedWebSocket(IEnumerable<string> incoming, Func<string, Task> onSend, WebSocketState initialState = WebSocketState.Open)
        {
            this.incoming = new Queue<string>(incoming);
            this.onSend = onSend;
            state = initialState;
        }

        public Action<string>? OnSendObserved { get; set; }
        public bool HadConcurrentSend { get; private set; }
        public WebSocketCloseStatus? LastCloseStatus { get; private set; }
        public override WebSocketCloseStatus? CloseStatus => LastCloseStatus;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => state;
        public override string? SubProtocol => null;

        public void AbortWithWebSocketException()
        {
            state = WebSocketState.Aborted;
            abortSignal.TrySetResult();
        }

        public override void Abort() => AbortWithWebSocketException();

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            LastCloseStatus = closeStatus;
            state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref activeSends) > 1)
                HadConcurrentSend = true;
            LastCloseStatus = closeStatus;
            state = WebSocketState.CloseSent;
            Interlocked.Decrement(ref activeSends);
            return Task.CompletedTask;
        }

        public override void Dispose() => abortSignal.TrySetResult();

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            if (pendingMessage.IsEmpty && incoming.Count > 0)
                pendingMessage = Encoding.UTF8.GetBytes(incoming.Dequeue());

            if (!pendingMessage.IsEmpty)
            {
                var copyCount = Math.Min(pendingMessage.Length, buffer.Count);
                pendingMessage.Span[..copyCount].CopyTo(buffer.AsSpan());
                pendingMessage = pendingMessage[copyCount..];
                return new WebSocketReceiveResult(copyCount, WebSocketMessageType.Text, endOfMessage: pendingMessage.IsEmpty);
            }

            await abortSignal.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "Abrupt client disconnect.");
        }

        public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref activeSends) > 1)
                HadConcurrentSend = true;
            try
            {
                var text = Encoding.UTF8.GetString(buffer.Array!, buffer.Offset, buffer.Count);
                OnSendObserved?.Invoke(text);
                await onSend(text).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref activeSends);
            }
        }
    }
}

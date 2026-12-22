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

        var encrypted = BroadcastSigning.EncryptPayload(masterKey, vaultChannelA, "{\"secret\":\"top-secret-payload-value\"}");
        Assert.DoesNotContain("top-secret-payload-value", encrypted, StringComparison.Ordinal);
        Assert.Equal("{\"secret\":\"top-secret-payload-value\"}", BroadcastSigning.DecryptPayload(authA.SharedSecret, vaultChannelA, encrypted));

        // Wrong channel AAD or wrong key fails authenticated decryption.
        Assert.ThrowsAny<CryptographicException>(() =>
            BroadcastSigning.DecryptPayload(authB.SharedSecret, vaultChannelB, encrypted));
        Assert.Throws<CryptographicException>(() =>
            BroadcastSigning.DecryptPayload(authA.SharedSecret, vaultChannelA, "{\"nonce\":\"x\"}"));
        Assert.Throws<CryptographicException>(() =>
            BroadcastSigning.DecryptPayload(authA.SharedSecret, vaultChannelA,
                JsonSerializer.Serialize(new { nonce = Convert.ToBase64String(new byte[12]), ciphertext = Convert.ToBase64String(new byte[4]) })));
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
            await Task.WhenAll(slowSubscribed.Task, fastSubscribed.Task).WaitAsync(TimeSpan.FromSeconds(5), Token);

            // First WS connection lazily subscribed exactly once.
            Assert.Equal(1, backplane.SubscribeCalls);

            await hub.BroadcastAsync(["news"], "BreakingNews", "{\"ok\":true}", null, Token);
            await slowSendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            var fastPayload = await fastReceivedEvent.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Contains("BreakingNews", fastPayload, StringComparison.Ordinal);

            // Release slow socket and abruptly disconnect both via WebSocketException - must exit cleanly without throwing.
            releaseSlowSend.TrySetResult();
            slowSocket.AbortWithWebSocketException();
            fastSocket.AbortWithWebSocketException();
            await Task.WhenAll(slowConn, fastConn).WaitAsync(TimeSpan.FromSeconds(5), Token);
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
        Assert.Contains("4009", await errorReceived.Task.WaitAsync(TimeSpan.FromSeconds(5), Token), StringComparison.Ordinal);
        Assert.False(checkSocket.HadConcurrentSend);

        // Connection cancellation and unregistered close/error paths exit cleanly without throwing.
        using var cancelCts = new CancellationTokenSource();
        using var cancelSocket = new ScriptedWebSocket(incoming: [], onSend: _ => cancelCts.CancelAsync());
        await hub.HandleConnectionAsync(cancelSocket, "app-key", cancelCts.Token);

        using var closeReceivedSocket = new ScriptedWebSocket(incoming: [], onSend: _ => Task.CompletedTask, initialState: WebSocketState.CloseReceived);
        await hub.HandleConnectionAsync(closeReceivedSocket, "wrong-key", Token);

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
        public override WebSocketCloseStatus? CloseStatus => null;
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
            state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref activeSends) > 1)
                HadConcurrentSend = true;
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

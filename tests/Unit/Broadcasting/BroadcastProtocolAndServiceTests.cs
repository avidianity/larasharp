using System.Diagnostics.CodeAnalysis;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastProtocolAndServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ProtocolParserHandlesMalformedFramesStringifiedPayloadsAndPresenceEdgeCases()
    {
        Assert.False(BroadcastProtocol.TryParseFrame("{bad", out _, out _, out _, out _));
        Assert.False(BroadcastProtocol.TryParseFrame("[]", out _, out _, out _, out _));
        Assert.False(BroadcastProtocol.TryParseFrame("{\"event\":\"\"}", out _, out _, out _, out _));
        Assert.False(BroadcastProtocol.TryParseFrame("{\"event\":123}", out _, out _, out _, out _));

        Assert.True(BroadcastProtocol.TryParseFrame("{\"event\":\"pusher:ping\"}", out var ev, out var ch, out _, out var raw));
        Assert.Equal("pusher:ping", ev);
        Assert.Null(ch);
        Assert.Equal("{}", raw);

        using var stringDataDoc = JsonDocument.Parse("\"{\\\"channel\\\":\\\"private-a\\\",\\\"auth\\\":\\\"k:s\\\",\\\"channel_data\\\":{\\\"user_id\\\":1}}\"");
        Assert.True(BroadcastProtocol.TryParseSubscribe(stringDataDoc.RootElement, out var subCh, out var auth, out var cd));
        Assert.Equal("private-a", subCh);
        Assert.Equal("k:s", auth);
        Assert.Equal("{\"user_id\":1}", cd);

        using var invalidSubDoc = JsonDocument.Parse("123");
        Assert.False(BroadcastProtocol.TryParseSubscribe(invalidSubDoc.RootElement, out _, out _, out _));

        using var missingChDoc = JsonDocument.Parse("{\"auth\":\"x\"}");
        Assert.False(BroadcastProtocol.TryParseSubscribe(missingChDoc.RootElement, out _, out _, out _));

        using var badStrSubDoc = JsonDocument.Parse("\"{not-json\"");
        Assert.False(BroadcastProtocol.TryParseSubscribe(badStrSubDoc.RootElement, out _, out _, out _));

        Assert.False(BroadcastProtocol.TryParsePresenceMember(null, out _));
        Assert.False(BroadcastProtocol.TryParsePresenceMember("{bad", out _));
        Assert.False(BroadcastProtocol.TryParsePresenceMember("[]", out _));
        Assert.False(BroadcastProtocol.TryParsePresenceMember("{}", out _));
        Assert.False(BroadcastProtocol.TryParsePresenceMember("{\"user_id\":\"\"}", out _));

        Assert.True(BroadcastProtocol.TryParsePresenceMember("{\"user_id\":42}", out var numericMember));
        Assert.Equal("42", numericMember.UserId);
        Assert.Equal(JsonValueKind.Object, numericMember.UserInfo.ValueKind);

        Assert.True(BroadcastProtocol.TryParsePresenceMember("{\"user_id\":true,\"user_info\":{\"name\":\"Bob\"}}", out var boolMember));
        Assert.Equal("True", boolMember.UserId);
    }

    [Fact]
    public async Task PayloadBuilderChannelsServiceProviderAndJobEdgeCases()
    {
        var indexerEvent = new IndexedBroadcastEvent("ok");
        var payload = BroadcastPayloadBuilder.BuildPayload(indexerEvent);
        Assert.Single(payload);
        Assert.Equal("ok", payload["Label"]);

        var richJson = """{"flag":false,"pi":3.5,"empty":null,"nested":{"a":1},"list":[1,"two"]}""";
        var deserialized = BroadcastPayloadBuilder.DeserializePayload(richJson);
        Assert.Equal(false, deserialized["flag"]);
        Assert.Equal(3.5d, deserialized["pi"]);
        Assert.Null(deserialized["empty"]);
        var nested = Assert.IsType<Dictionary<string, object?>>(deserialized["nested"]);
        Assert.Equal(1L, nested["a"]);
        var list = Assert.IsType<object?[]>(deserialized["list"]);
        Assert.Equal(2, list.Length);

        Assert.Throws<InvalidDataException>(() => BroadcastPayloadBuilder.DeserializePayload("[]"));

        // Empty channels short-circuit across manager, drivers, and envelope builder.
        var manager = new BroadcastManager(new ArrayBroadcastDriver());
        await manager.BroadcastAsync([], "Ignored", new Dictionary<string, object?>(), cancellationToken: Token);
        await manager.BroadcastEventAsync(new EmptyChannelsEvent(), cancellationToken: Token);

        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions());
        await using var hubLifetime = hub.ConfigureAwait(false);
        var wsDriver = new WebSocketBroadcastDriver(hub, new WebSocketBroadcastOptions());
        await wsDriver.BroadcastAsync([], "Ignored", new Dictionary<string, object?>(), cancellationToken: Token);

        using var http = new HttpClient();
        var pusher = new PusherBroadcastDriver(http, new PusherBroadcastOptions("1", "k", new Secret("s")));
        await pusher.BroadcastAsync([], "Ignored", new Dictionary<string, object?>(), cancellationToken: Token);

        // Channel equality and metadata properties.
        var channel = new Channel("news");
        object otherObject = "news";
        Assert.False(channel.Equals(otherObject));
        Assert.True(channel.Equals((object)new Channel("news")));
        Assert.Equal("Broadcasting", new BroadcastEndpointMetadata().Subsystem);

        // IBroadcaster default RegisterChannel overloads.
        var fake = new BroadcastFake();
        IBroadcaster iface = fake;
        iface.RegisterChannel("async.{id}", (_, _, _) => Task.FromResult<object?>(true));
        iface.RegisterChannel<AllowAllChannel>("typed.{id}");
        Assert.True(fake.Channels.TryMatch("private-async.5", out var asyncMatch));
        Assert.Equal("async.{id}", asyncMatch.Pattern);
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], "Test"));
        Assert.True((await fake.AuthorizeAsync(user, "private-typed.5", "1.1", Token)).Authorized);

        // BroadcastEventJob requires IBroadcaster in JobContext.Services.
        var clock = new Clock();
        var jobRegistry = new JobRegistry();
        jobRegistry.Add(typeof(BroadcastEventJob));
        var syncQueue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new SyncQueueDriver())],
            Default = "sync",
            Registry = jobRegistry,
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
            Services = null,
        });
        var job = new BroadcastEventJob { Channels = ["a"], EventName = "E", PayloadJson = "{}" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => syncQueue.DispatchAsync(job, Token));

        // Service provider resolves pusher/reverb when configured and throws when missing.
        using var fixture = new Fixture();
        var defaultOptions = ApplicationOptions.Load(fixture.PathName);
        var services = new ServiceCollection();
        services.AddSingleton(defaultOptions);
        var providerModule = new BroadcastingServiceProvider();
        providerModule.Register(services);
        await using (var sp = services.BuildServiceProvider())
        {
            await providerModule.BootAsync(sp, Token);
            Assert.IsType<NullBroadcastDriver>(sp.GetRequiredService<IBroadcastDriver>());
            Assert.IsType<LogBroadcastDriver>(sp.GetRequiredKeyedService<IBroadcastDriver>("log"));
            Assert.IsType<ArrayBroadcastDriver>(sp.GetRequiredKeyedService<IBroadcastDriver>("array"));
            Assert.IsType<WebSocketBroadcastDriver>(sp.GetRequiredKeyedService<IBroadcastDriver>("websocket"));
            Assert.Throws<InvalidOperationException>(() => sp.GetRequiredKeyedService<IBroadcastDriver>("pusher"));
            Assert.Throws<InvalidOperationException>(() => sp.GetRequiredKeyedService<IBroadcastDriver>("reverb"));
        }

        await File.AppendAllTextAsync(fixture.PathName, "\nBROADCAST_CONNECTION=pusher\nPUSHER_APP_ID=1\nPUSHER_APP_KEY=k\nPUSHER_APP_SECRET=s\n", Token);
        var pusherOptions = ApplicationOptions.Load(fixture.PathName);
        var pusherServices = new ServiceCollection();
        pusherServices.AddSingleton(pusherOptions);
        new BroadcastingServiceProvider().Register(pusherServices);
        await using (var sp = pusherServices.BuildServiceProvider())
        {
            Assert.IsType<PusherBroadcastDriver>(sp.GetRequiredKeyedService<IBroadcastDriver>("pusher"));
            Assert.IsType<PusherBroadcastDriver>(sp.GetRequiredKeyedService<IBroadcastDriver>("reverb"));
        }

        // BroadcastClientConnection send after dispose is a safe no-op.
        using var fakeSocket = new ClosedWebSocket();
        var connection = new BroadcastClientConnection("1.1", fakeSocket);
        await connection.SendTextAsync("{}", Token);
        connection.Dispose();
        connection.Dispose();
        await connection.SendTextAsync("{}", Token);
    }

    private sealed class IndexedBroadcastEvent(string label) : IShouldBroadcast
    {
        public string Label { get; } = label;
        public string this[int index] => Label + index;
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("indexed")];
    }

    private sealed class EmptyChannelsEvent : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [];
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Activated via DI by BroadcastChannelRegistry.")]
    private sealed class AllowAllChannel : IBroadcastChannel
    {
        public Task<object?> JoinAsync(ClaimsPrincipal user, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken = default) =>
            Task.FromResult<object?>(true);
    }

    private sealed class ClosedWebSocket : WebSocket
    {
        public override WebSocketCloseStatus? CloseStatus => WebSocketCloseStatus.NormalClosure;
        public override string? CloseStatusDescription => "Closed";
        public override WebSocketState State => WebSocketState.Closed;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Dispose() { }
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) => throw new NotSupportedException();
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

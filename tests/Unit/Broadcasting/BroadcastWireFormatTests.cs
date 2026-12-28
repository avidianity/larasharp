using System.Net;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Fixes the exact bytes that Pusher, the servers of the application, and Redis receive.</summary>
public sealed class BroadcastWireFormatTests
{
    private const string Plain = """{"id":7,"name":"\u00E9\u003Cb\u003E","tags":["a",null],"nested":{"Key":1.5}}""";
    private const string Encrypted = """{"nonce":"a+/=","ciphertext":"private-encrypted-x"}""";
    private const string PlainInPusher =
        """{\u0022id\u0022:7,\u0022name\u0022:\u0022\\u00E9\\u003Cb\\u003E\u0022,\u0022tags\u0022:[\u0022a\u0022,null],\u0022nested\u0022:{\u0022Key\u0022:1.5}}""";
    private const string EncryptedInPusher =
        """{\u0022nonce\u0022:\u0022a\u002B/=\u0022,\u0022ciphertext\u0022:\u0022private-encrypted-x\u0022}""";

    private static readonly string[] Channels = ["orders", "private-encrypted-x", "private-y"];

    private static readonly Dictionary<string, object?> Payload = new()
    {
        ["id"] = 7,
        ["name"] = "é<b>",
        ["tags"] = new object?[] { "a", null },
        ["nested"] = new Dictionary<string, object?> { ["Key"] = 1.5 },
    };

    [Fact]
    public async Task EveryTransportKeepsItsExactBytes()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nPUSHER_APP_ID=1\nPUSHER_APP_KEY=k\nPUSHER_APP_SECRET=s\n", token);
        using var http = new RecordingHandler();
        using var client = new HttpClient(http);
        var backplane = new FaultyBackplane();
        var redis = new FakeRedisConnection();
        var services = new ServiceCollection()
            .AddSingleton(SettingsStore.Load(fixture.PathName))
            .AddSingleton<IBroadcastEncrypter>(new FixedEncrypter())
            .AddSingleton<IBroadcastBackplane>(backplane)
            .AddSingleton<IRedisConnection>(redis)
            .AddKeyedSingleton("broadcast.pusher", client);
        new BroadcastingServiceProvider().Register(services);
        new EncryptionBroadcastingServiceProvider().Register(services);
        new PusherBroadcastingServiceProvider().Register(services);
        new RedisBroadcastingServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        var broadcaster = provider.GetRequiredService<IBroadcaster>();

        foreach (var connection in new[] { "pusher", "websocket", "redis" })
            await broadcaster.BroadcastAsync(Channels, "sav<ed>", Payload, "1.2", connection, token);
        await broadcaster.BroadcastAsync(["orders"], "saved", Payload, connection: "redis", cancellationToken: token);

        Assert.Equal(
            [
                $$"""{"name":"sav\u003Ced\u003E","channels":["private-encrypted-x"],"data":"{{EncryptedInPusher}}","socket_id":"1.2"}""",
                $$"""{"name":"sav\u003Ced\u003E","channels":["orders","private-y"],"data":"{{PlainInPusher}}","socket_id":"1.2"}""",
            ],
            http.Bodies);
        Assert.Equal(
            [("private-encrypted-x", "sav<ed>", Encrypted, "1.2"), ("orders,private-y", "sav<ed>", Plain, "1.2")],
            backplane.Published.Select(static message => (string.Join(',', message.Channels), message.EventName, message.DataJson, message.SocketId)));
        Assert.Equal(
            [
                ("orders", $$"""{"event":"sav\u003Ced\u003E","data":{{Plain}},"socket":"1.2"}"""),
                ("private-encrypted-x", $$"""{"event":"sav\u003Ced\u003E","data":{{Encrypted}},"socket":"1.2"}"""),
                ("private-y", $$"""{"event":"sav\u003Ced\u003E","data":{{Plain}},"socket":"1.2"}"""),
                ("orders", $$"""{"event":"saved","data":{{Plain}},"socket":null}"""),
            ],
            redis.Published.OrderBy(static message => message.Message.EndsWith("null}", StringComparison.Ordinal))
                .ThenBy(static message => message.Channel, StringComparer.Ordinal));
    }

    private sealed class FixedEncrypter : IBroadcastEncrypter
    {
        public string Encrypt(string channelName, string payloadJson) => $$"""{"nonce":"a+/=","ciphertext":"{{channelName}}"}""";
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}

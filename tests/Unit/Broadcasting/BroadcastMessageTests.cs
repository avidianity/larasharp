using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Proves that the manager encrypts for every driver, once for each event.</summary>
public sealed class BroadcastMessageTests
{
    private const string Marker = "4111-secret";
    private const string Json = $$"""{"card":"{{Marker}}"}""";
    private static readonly Secret MasterKey = new(Convert.ToBase64String(new byte[32]));
    private static readonly string[] Mixed = ["orders", "private-encrypted-a", "private-y", "private-encrypted-b"];
    private static readonly Dictionary<string, object?> Payload = new() { ["card"] = Marker };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CustomDriverReceivesEncryptedDataWithoutAskingForIt()
    {
        var driver = new CustomDriver();
        var manager = new BroadcastManager(driver, encrypter: new BroadcastEncrypter(MasterKey));

        await manager.BroadcastAsync(Mixed, "saved", Payload, "1.2", connection: null, "App.Saved", Token);

        var message = Assert.Single(driver.Messages);
        Assert.Equal(Mixed, message.Channels);
        Assert.Equal(("saved", "1.2", "App.Saved"), (message.EventName, message.SocketId, message.EventTypeName));
        Assert.Equal(
            [("private-encrypted-a", true), ("private-encrypted-b", true), ("orders,private-y", false)],
            message.Deliveries.Select(static delivery => (string.Join(',', delivery.Channels), delivery.IsEncrypted)));
        Assert.Equal(Json, message.Deliveries[2].DataJson);
        foreach (var delivery in message.Deliveries.Take(2))
        {
            Assert.DoesNotContain(Marker, delivery.DataJson, StringComparison.Ordinal);
            Assert.Equal(Json, BroadcastEncrypter.Decrypt(SharedSecret(delivery.Channels[0]), delivery.DataJson));
        }
    }

    [Fact]
    public async Task NothingPublicShowsThePlainPayloadOfAnEncryptedChannel()
    {
        var driver = new CustomDriver();
        await new BroadcastManager(driver, encrypter: new BroadcastEncrypter(MasterKey))
            .BroadcastAsync(["private-encrypted-a"], "saved", Payload, cancellationToken: Token);
        var message = Assert.Single(driver.Messages);

        Assert.DoesNotContain(Marker, JsonSerializer.Serialize(message), StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, message.ToString()!, StringComparison.Ordinal);
        Assert.Equal(
            ["Channels", "Deliveries", "EventName", "EventTypeName", "SocketId"],
            typeof(BroadcastMessage).GetProperties().Select(static property => property.Name).Order(StringComparer.Ordinal));
        Assert.Empty(typeof(BroadcastMessage).GetConstructors());
        Assert.Empty(typeof(BroadcastDelivery).GetConstructors());
    }

    [Fact]
    public async Task SeveralDriversSendOneMessageThatWasEncryptedOnce()
    {
        var redis = new FakeRedisConnection();
        var backplane = new FaultyBackplane();
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions(), backplane);
        await using var lifetime = hub.ConfigureAwait(true);
        var array = new ArrayBroadcastDriver();
        var fanOut = new FanOutDriver(
            [new RedisBroadcastDriver(redis), new WebSocketBroadcastDriver(hub, new WebSocketBroadcastOptions()), array]);
        var encrypter = new CountingEncrypter();

        await new BroadcastManager(fanOut, encrypter: encrypter).BroadcastAsync(Mixed, "saved", Payload, cancellationToken: Token);

        Assert.Equal(["private-encrypted-a", "private-encrypted-b"], encrypter.Channels);
        var published = redis.Published.ToDictionary(static item => item.Channel, static item => JsonElement.Parse(item.Message).GetProperty("data").GetRawText());
        foreach (var message in backplane.Published)
            Assert.All(message.Channels, channel => Assert.Equal(message.DataJson, published[channel]));
        Assert.Equal(Mixed.Order(StringComparer.Ordinal), backplane.Published.SelectMany(static message => message.Channels).Order(StringComparer.Ordinal));
        Assert.Equal(Mixed.Order(StringComparer.Ordinal), published.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(3, Assert.Single(array.Sent).Deliveries.Count);
    }

    [Fact]
    public async Task OneCallForEachConnectionEncryptsAgain()
    {
        var encrypter = new CountingEncrypter();
        var manager = new BroadcastManager(new CustomDriver(), additionalDrivers: [new RedisBroadcastDriver(new FakeRedisConnection())], encrypter: encrypter);

        foreach (var connection in new[] { "custom", "redis" })
            await manager.BroadcastAsync(["private-encrypted-a"], "saved", Payload, connection: connection, cancellationToken: Token);

        Assert.Equal(2, encrypter.Channels.Count);
    }

    [Fact]
    public async Task OnlyDriversThatSendDataNeedTheMasterKey()
    {
        var log = new LogBroadcastDriver(NullLogger<LogBroadcastDriver>.Instance);
        var array = new ArrayBroadcastDriver();
        var custom = new CustomDriver();
        var redis = new FakeRedisConnection();
        var manager = new BroadcastManager(
            new NullBroadcastDriver(), additionalDrivers: [log, array, custom, new RedisBroadcastDriver(redis)], encrypter: new BroadcastEncrypter(null));

        foreach (var connection in new[] { "null", "log", "array" })
            await manager.BroadcastAsync(Mixed, "saved", Payload, connection: connection, cancellationToken: Token);
        foreach (var connection in new[] { "custom", "redis" })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => manager.BroadcastAsync(Mixed, "saved", Payload, connection: connection, cancellationToken: Token));
            Assert.StartsWith("BROADCAST_ENCRYPTION_MASTER_KEY is required", error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(Marker, Assert.Single(array.Sent).PlainPayload["card"]);
        Assert.Empty(custom.Messages);
        Assert.Empty(redis.Published);
    }

    [Fact]
    public async Task DriverMarkedAsLocalStillCannotReadThePlainPayload()
    {
        var driver = new LocalDriver();
        await new BroadcastManager(driver, encrypter: new BroadcastEncrypter(null))
            .BroadcastAsync(["private-encrypted-a"], "saved", Payload, cancellationToken: Token);
        Assert.Throws<InvalidOperationException>(() => driver.Last!.Deliveries);

        await new BroadcastManager(driver, encrypter: new BroadcastEncrypter(MasterKey))
            .BroadcastAsync(["private-encrypted-a"], "saved", Payload, cancellationToken: Token);
        Assert.DoesNotContain(Marker, Assert.Single(driver.Last!.Deliveries).DataJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThirdPartyDriverCannotReadThePlainPayloadThroughARecorder(bool registered)
    {
        var array = new ArrayBroadcastDriver();
        var fake = new BroadcastFake();
        var spy = new FanOutDriver([array, fake]);
        var manager = new BroadcastManager(spy, additionalDrivers: registered ? [array, fake] : null, encrypter: new BroadcastEncrypter(MasterKey));

        await manager.BroadcastAsync(Mixed, "saved", Payload, cancellationToken: Token);

        foreach (var record in new[] { Assert.Single(array.Sent), Assert.Single(fake.Recorded) })
        {
            var error = Assert.Throws<InvalidOperationException>(() => record.PlainPayload);
            Assert.StartsWith("The plain payload of 'saved' was not recorded, because another driver passed on this event", error.Message, StringComparison.Ordinal);
            Assert.Equal(Mixed, record.Channels);
            Assert.Equal([true, true, false], record.Deliveries.Select(static delivery => delivery.IsEncrypted));
            Assert.All(record.Deliveries.Take(2), static delivery => Assert.DoesNotContain(Marker, delivery.DataJson, StringComparison.Ordinal));
            Assert.Equal("saved on " + string.Join(", ", Mixed), record.ToString());
        }

        await manager.BroadcastAsync(["orders", "private-y"], "saved", Payload, cancellationToken: Token);
        Assert.Equal(Marker, array.Sent[1].PlainPayload["card"]);
        Assert.Empty(array.Sent[1].Deliveries);
    }

    [Fact]
    public async Task ClientsOfTheRedisDriverGetTheKeyOfTheirTenant()
    {
        const string channel = "private-encrypted-a";
        var redis = new FakeRedisConnection();
        var scope = new SettableScope();
        var driver = new RedisBroadcastDriver(redis, isolationScope: scope, encryptionMasterKey: MasterKey);
        var manager = new BroadcastManager(driver, encrypter: new BroadcastEncrypter(MasterKey, scope));
        var secrets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tenant in (string?[])[null, "aa", "bb"])
        {
            scope.Current = tenant;
            await manager.BroadcastAsync([channel], "saved", Payload, cancellationToken: Token);
            var secret = (await driver.AuthorizeAsync(channel, "1.2", cancellationToken: Token)).SharedSecret!;
            Assert.Equal(Json, BroadcastEncrypter.Decrypt(secret, JsonElement.Parse(redis.Published.Last().Message).GetProperty("data").GetRawText()));
            Assert.True(secrets.Add(secret));
        }

        Assert.Null((await driver.AuthorizeAsync("private-a", "1.2", cancellationToken: Token)).SharedSecret);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RedisBroadcastDriver(redis).AuthorizeAsync(channel, "1.2", cancellationToken: Token));
    }

    private static string SharedSecret(string channel) => Convert.ToBase64String(BroadcastSigning.DeriveSharedSecret(MasterKey, channel));

    /// <summary>A driver whose author never thought about encryption.</summary>
    private sealed class CustomDriver : IBroadcastDriver
    {
        public List<BroadcastMessage> Messages { get; } = [];
        public string Name => "custom";

        public Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task<BroadcastAuthResult> AuthorizeAsync(
            string channelName, string socketId, object? channelData = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(BroadcastAuthResult.Denied());
    }

    private sealed class LocalDriver : ILocalBroadcastDriver
    {
        public BroadcastMessage? Last { get; private set; }
        public string Name => "local";

        public Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
        {
            Last = message;
            return Task.CompletedTask;
        }

        public Task<BroadcastAuthResult> AuthorizeAsync(
            string channelName, string socketId, object? channelData = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(BroadcastAuthResult.Denied());
    }

    private sealed class FanOutDriver(IReadOnlyList<IBroadcastDriver> drivers) : IBroadcastDriver
    {
        public string Name => "fan-out";

        public async Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
        {
            foreach (var driver in drivers)
                await driver.BroadcastAsync(message, cancellationToken).ConfigureAwait(false);
        }

        public Task<BroadcastAuthResult> AuthorizeAsync(
            string channelName, string socketId, object? channelData = null, CancellationToken cancellationToken = default) =>
            drivers[0].AuthorizeAsync(channelName, socketId, channelData, cancellationToken);
    }

    private sealed class CountingEncrypter : IBroadcastEncrypter
    {
        private readonly BroadcastEncrypter inner = new(MasterKey);
        public List<string> Channels { get; } = [];

        public string Encrypt(string channelName, string payloadJson)
        {
            Channels.Add(channelName);
            return inner.Encrypt(channelName, payloadJson);
        }
    }
}

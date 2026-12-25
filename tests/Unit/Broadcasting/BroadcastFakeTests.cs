using System.Security.Claims;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Testing;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastFakeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FakeRegistersInDiRecordsBroadcastsAndAsserts()
    {
        var services = new ServiceCollection();
        var fake = BroadcastFake.Register(services);
        await using var provider = services.BuildServiceProvider();

        var broadcaster = provider.GetRequiredService<IBroadcaster>();
        Assert.Same(fake, broadcaster);
        Assert.Same(fake, provider.GetRequiredService<IBroadcastDriver>());
        Assert.Same(fake, broadcaster.Connection("any"));

        fake.AssertNothingSent();
        fake.AssertNotSent<FakeOrderEvent>();
        fake.AssertNotSent("custom.event");

        await broadcaster.BroadcastEventAsync(new FakeOrderEvent(7), cancellationToken: Token);
        await broadcaster.BroadcastAsync(["updates"], "custom.event", new Dictionary<string, object?> { ["ok"] = true }, "1.2", cancellationToken: Token);

        Assert.Equal(2, fake.Recorded.Count);
        fake.AssertSent<FakeOrderEvent>(record => Equals(record.PlainPayload["OrderId"], 7));
        fake.AssertSent("custom.event", record => record.SocketId == "1.2");
        fake.AssertSentOn("private-orders.7");
        fake.AssertSentOn("updates", record => record.EventName == "custom.event");
        fake.AssertSentTimes<FakeOrderEvent>(1);
        fake.AssertSentTimes("custom.event", 1);

        Assert.Throws<InvalidOperationException>(() => fake.AssertNothingSent());
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotSent<FakeOrderEvent>());
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotSent("custom.event"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertSent("missing.event"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentOn("missing-channel"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentTimes<FakeOrderEvent>(2));
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentTimes("custom.event", 3));

        broadcaster.RegisterChannel("orders.{id}", (_, parameters) => parameters["id"] == "7");
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], "Test"));
        var auth = await fake.AuthorizeAsync(user, "private-orders.7", "1.2", Token);
        Assert.True(auth.Authorized);

        using (fake.SetCurrentSocketId("9.9"))
            Assert.Equal("9.9", fake.GetCurrentSocketId());
        Assert.Null(fake.GetCurrentSocketId());

        fake.Reset();
        fake.AssertNothingSent();
    }

    [Fact]
    public async Task FakeRecordsEncryptedChannelsWithoutThePackageButNeverReturnsPlainText()
    {
        var services = new ServiceCollection();
        var fake = BroadcastFake.Register(services);
        await using var provider = services.BuildServiceProvider();

        await fake.BroadcastAsync(["private-encrypted-x"], "saved", new Dictionary<string, object?> { ["id"] = 1 }, cancellationToken: Token);

        fake.AssertSentOn("private-encrypted-x");
        Assert.Throws<NotSupportedException>(() => provider.GetRequiredService<IBroadcastEncrypter>().Encrypt("private-encrypted-x", "{}"));
    }

    private sealed record FakeOrderEvent(int OrderId) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new PrivateChannel($"orders.{OrderId}")];
    }
}

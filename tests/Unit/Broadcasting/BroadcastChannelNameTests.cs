using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Proves that a name that only looks like a protected channel is refused instead of sent as a public channel.</summary>
public sealed class BroadcastChannelNameTests
{
    private static readonly Dictionary<string, object?> Payload = new() { ["card"] = "4111-secret" };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Private-Encrypted-x", "private-encrypted-")]
    [InlineData("private-Encrypted-x", "private-encrypted-")]
    [InlineData("PRIVATE-ENCRYPTED-x", "private-encrypted-")]
    [InlineData(" private-encrypted-x", "private-encrypted-")]
    [InlineData("private-encrypted-x ", "private-encrypted-")]
    [InlineData("\tprivate-x", "private-")]
    [InlineData("Private-x", "private-")]
    [InlineData("private-x\n", "private-")]
    [InlineData("Presence-x", "presence-")]
    public async Task NameThatOnlyLooksProtectedIsRefusedEverywhere(string name, string prefix)
    {
        var driver = new ArrayBroadcastDriver(new BroadcastEncrypter(null));
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions());
        await using var lifetime = hub.ConfigureAwait(true);
        Func<Task>[] attempts =
        [
            () => Task.FromResult(new Channel(name)),
            () => new BroadcastManager(driver, encrypter: new BroadcastEncrypter(null)).BroadcastAsync(["orders", name], "saved", Payload, cancellationToken: Token),
            () => new BroadcastManager(new NullBroadcastDriver()).BroadcastAsync([name], "saved", Payload, cancellationToken: Token),
            () => driver.BroadcastAsync([name], "saved", Payload, cancellationToken: Token),
            () => hub.BroadcastAsync([name], "saved", "{}", cancellationToken: Token),
            () => Task.FromResult(BroadcastDelivery.Prepare([name], Payload, encrypter: null)),
        ];

        foreach (var attempt in attempts)
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(attempt);
            Assert.StartsWith(
                $"Channel '{name}' is not a valid '{prefix}' channel. Write the prefix in lowercase, without spaces around the name.",
                error.Message, StringComparison.Ordinal);
        }
        Assert.Empty(driver.Sent);
    }

    [Theory]
    [InlineData("Orders")]
    [InlineData("privateer")]
    [InlineData("my-Private-x")]
    [InlineData("private-X")]
    public void OtherNamesStayValid(string name) => Assert.Equal(name, new Channel(name).Name);
}

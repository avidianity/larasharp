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
    [InlineData("Private-x", "private-")]
    [InlineData("private-x ", "private-")]
    [InlineData("Presence-x", "presence-")]
    [InlineData("\u00a0private-x", "private-", "<U+00A0>private-x")]
    [InlineData("\u200bprivate-x", "private-", "<U+200B>private-x")]
    [InlineData("\u200b private-x", "private-", "<U+200B> private-x")]
    [InlineData("\u3164private-x", "private-", "<U+3164>private-x")]
    [InlineData("\u2800private-x", "private-", "<U+2800>private-x")]
    [InlineData("\u034fprivate-x", "private-", "<U+034F>private-x")]
    [InlineData("\ufe0fPresence-x", "presence-", "<U+FE0F>Presence-x")]
    [InlineData("pri\u00advate-x", "private-", "pri<U+00AD>vate-x")]
    [InlineData("private-\u200bencrypted-x", "private-encrypted-", "private-<U+200B>encrypted-x")]
    [InlineData("\U000e0001private-x", "private-", "<U+E0001>private-x")]
    [InlineData("private-x\u00a0", "private-", "private-x<U+00A0>")]
    public Task NameThatOnlyLooksProtectedIsRefusedEverywhere(string name, string prefix, string? shown = null) =>
        AssertRefusedEverywhereAsync(
            name, $"Channel '{shown ?? name}' is not a valid '{prefix}' channel. Start the name with the prefix in lowercase, without spaces around the name.");

    [Theory]
    [InlineData("\tprivate-x", "<U+0009>private-x")]
    [InlineData("private-x\n", "private-x<U+000A>")]
    [InlineData("orders\0", "orders<U+0000>")]
    [InlineData("orders\u0085", "orders<U+0085>")]
    public Task ControlCharacterIsRefusedEverywhere(string name, string shown) =>
        AssertRefusedEverywhereAsync(name, $"Channel '{shown}' contains a control character.");

    [Fact]
    public void ChannelTypesCheckTheirBaseNameToo()
    {
        Assert.Throws<ArgumentException>(() => new PrivateChannel("x "));
        Assert.Throws<ArgumentException>(() => new PrivateChannel("Encrypted-x"));
        Assert.Throws<ArgumentException>(() => new PrivateChannel("\u200bEncrypted-x"));
        Assert.Throws<ArgumentException>(() => new PresenceChannel("x "));
    }

    private static async Task AssertRefusedEverywhereAsync(string name, string message)
    {
        var driver = new ArrayBroadcastDriver();
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions());
        await using var lifetime = hub.ConfigureAwait(true);
        Func<Task>[] attempts =
        [
            () => Task.FromResult(new Channel(name)),
            () => new BroadcastManager(driver, encrypter: new BroadcastEncrypter(null)).BroadcastAsync(["orders", name], "saved", Payload, cancellationToken: Token),
            () => new BroadcastManager(new NullBroadcastDriver()).BroadcastAsync([name], "saved", Payload, cancellationToken: Token),
            () => hub.BroadcastAsync([name], "saved", "{}", cancellationToken: Token),
            () => Task.FromResult(BroadcastMessage.Prepare([name], "saved", Payload)),
        ];

        foreach (var attempt in attempts)
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(attempt).ConfigureAwait(true);
            Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        }
        Assert.Empty(driver.Sent);
    }

    [Theory]
    [InlineData("Orders")]
    [InlineData("privateer")]
    [InlineData("my-Private-x")]
    [InlineData("private-X")]
    [InlineData("\u0646\u0627\u0645\u0647\u200c\u0647\u0627")]
    [InlineData("private-\u0646\u0627\u0645\u0647\u200c\u0647\u0627")]
    [InlineData("\U0001F468\u200d\U0001F469\u200d\U0001F467")]
    [InlineData("caf\u00e9-private-x")]
    public void OtherNamesStayValid(string name) => Assert.Equal(name, new Channel(name).Name);
}

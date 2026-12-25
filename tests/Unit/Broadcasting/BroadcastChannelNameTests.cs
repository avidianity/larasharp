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
    [InlineData("\u00a0private-x", "private-")]
    [InlineData("Private-x", "private-")]
    [InlineData("private-x ", "private-")]
    [InlineData("Presence-x", "presence-")]
    public Task NameThatOnlyLooksProtectedIsRefusedEverywhere(string name, string prefix) =>
        AssertRefusedEverywhereAsync(
            name, $"Channel '{name}' is not a valid '{prefix}' channel. Write the prefix in lowercase, without spaces around the name.");

    [Theory]
    [InlineData("\u200bprivate-x", "<U+200B>private-x", "U+200B")]
    [InlineData("\ufeffprivate-encrypted-x", "<U+FEFF>private-encrypted-x", "U+FEFF")]
    [InlineData("pri\u00advate-x", "pri<U+00AD>vate-x", "U+00AD")]
    [InlineData("private-x\u202e", "private-x<U+202E>", "U+202E")]
    [InlineData("\U000e0001private-x", "<U+E0001>private-x", "U+E0001")]
    [InlineData("\tprivate-x", "<U+0009>private-x", "U+0009")]
    [InlineData("private-x\n", "private-x<U+000A>", "U+000A")]
    [InlineData("orders\0", "orders<U+0000>", "U+0000")]
    public Task InvisibleCharacterIsRefusedEverywhere(string name, string visibleName, string character) =>
        AssertRefusedEverywhereAsync(
            name, $"Channel '{visibleName}' contains the invisible character {character}. Remove control and format characters from the name.");

    [Fact]
    public void ChannelTypesCheckTheirBaseNameToo()
    {
        Assert.Throws<ArgumentException>(() => new PrivateChannel("x "));
        Assert.Throws<ArgumentException>(() => new PrivateChannel("Encrypted-x"));
        Assert.Throws<ArgumentException>(() => new PrivateChannel("\u200bx"));
        Assert.Throws<ArgumentException>(() => new EncryptedPrivateChannel("x\u200b"));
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
    public void OtherNamesStayValid(string name) => Assert.Equal(name, new Channel(name).Name);
}

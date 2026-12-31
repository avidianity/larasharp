using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class ChannelAndRegistryTests
{
    [Fact]
    public void ChannelTypesFormatPrefixesNormalizeAndCompareByName()
    {
        var pub = new Channel("orders");
        var priv = new PrivateChannel("orders.42");
        var enc = new EncryptedPrivateChannel("orders.42");
        var pres = new PresenceChannel("chat.lobby");

        Assert.Equal("orders", pub.Name);
        Assert.Equal("orders", pub.ToString());
        Assert.Equal("private-orders.42", priv.Name);
        Assert.Equal("private-encrypted-orders.42", enc.Name);
        Assert.Equal("presence-chat.lobby", pres.Name);

        Assert.Equal("orders", Channel.NormalizeName(pub.Name));
        Assert.Equal("orders.42", Channel.NormalizeName(priv.Name));
        Assert.Equal("orders.42", Channel.NormalizeName(enc.Name));
        Assert.Equal("chat.lobby", Channel.NormalizeName(pres.Name));

        Assert.False(Channel.RequiresAuthorization(pub.Name));
        Assert.True(Channel.RequiresAuthorization(priv.Name));
        Assert.True(Channel.RequiresAuthorization(enc.Name));
        Assert.True(Channel.RequiresAuthorization(pres.Name));

        Assert.True(Channel.IsPrivate(priv.Name));
        Assert.True(Channel.IsPrivate(enc.Name));
        Assert.False(Channel.IsPrivate(pres.Name));
        Assert.True(Channel.IsEncryptedPrivate(enc.Name));
        Assert.False(Channel.IsEncryptedPrivate(priv.Name));
        Assert.True(Channel.IsPresence(pres.Name));

        Assert.Equal(new Channel("private-orders.42"), priv);
        Assert.Equal(new Channel("private-orders.42").GetHashCode(), priv.GetHashCode());
        Assert.NotEqual(pub, priv);
        Assert.Throws<ArgumentException>(() => new Channel(" "));
        Assert.Throws<ArgumentException>(() => new PrivateChannel(""));
    }

    [Fact]
    public async Task RegistryMatchesWildcardsNormalizesPrefixesAndResolvesTypedChannels()
    {
        var registry = new BroadcastChannelRegistry();
        registry.Channel("orders.{orderId}", (user, parameters) =>
            user.FindFirstValue(ClaimTypes.NameIdentifier) == parameters["orderId"]);
        registry.Channel("teams.{teamId}.rooms.{roomId}", (user, parameters, _) =>
            Task.FromResult<object?>(new Dictionary<string, object?>
            {
                ["id"] = user.FindFirstValue(ClaimTypes.NameIdentifier),
                ["team"] = parameters["teamId"],
                ["room"] = parameters["roomId"],
            }));
        registry.Channel<RoomBroadcastChannel>("presence-lobby.{slug}");

        await using var provider = new ServiceCollection()
            .AddSingleton(new AllowedSlug("vip"))
            .BuildServiceProvider();

        var user = AuthenticatedUser("42");

        Assert.True(registry.TryMatch("private-orders.42", out var orderMatch));
        Assert.Equal("42", orderMatch.Parameters["orderId"]);
        Assert.Equal(true, await orderMatch.InvokeAsync(provider, user, orderMatch.Parameters, TestContext.Current.CancellationToken));

        Assert.True(registry.TryMatch("private-encrypted-orders.99", out var encMatch));
        Assert.Equal(false, await encMatch.InvokeAsync(provider, user, encMatch.Parameters, TestContext.Current.CancellationToken));

        Assert.True(registry.TryMatch("presence-teams.alpha.rooms.general", out var teamMatch));
        Assert.Equal("alpha", teamMatch.Parameters["teamId"]);
        Assert.Equal("general", teamMatch.Parameters["roomId"]);
        var presenceData = Assert.IsType<Dictionary<string, object?>>(
            await teamMatch.InvokeAsync(provider, user, teamMatch.Parameters, TestContext.Current.CancellationToken));
        Assert.Equal("42", presenceData["id"]);

        Assert.True(registry.TryMatch("presence-lobby.vip", out var typedMatch));
        Assert.Equal(true, await typedMatch.InvokeAsync(provider, user, typedMatch.Parameters, TestContext.Current.CancellationToken));

        Assert.False(registry.TryMatch("private-unknown.1", out _));

        // Re-registering the same pattern overrides the prior handler.
        registry.Channel("orders.{orderId}", (_, _) => false);
        Assert.True(registry.TryMatch("private-orders.42", out var replaced));
        Assert.Equal(false, await replaced.InvokeAsync(provider, user, replaced.Parameters, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ExplicitPrefixRestrictionsPreventCrossPrefixAuthorization()
    {
        var registry = new BroadcastChannelRegistry();
        registry.Channel("presence-room.{id}", (_, _) => true);
        registry.Channel("private-secret.{id}", (_, _) => true);
        registry.Channel("private-encrypted-vault.{id}", (_, _) => true);
        registry.Channel("shared.{id}", (_, _) => true);

        Assert.True(registry.TryMatch("presence-room.1", out _));
        Assert.False(registry.TryMatch("private-room.1", out _));
        Assert.False(registry.TryMatch("private-encrypted-room.1", out _));
        Assert.False(registry.TryMatch("room.1", out _));

        Assert.True(registry.TryMatch("private-secret.1", out _));
        Assert.False(registry.TryMatch("presence-secret.1", out _));
        Assert.False(registry.TryMatch("private-encrypted-secret.1", out _));

        Assert.True(registry.TryMatch("private-encrypted-vault.1", out _));
        Assert.False(registry.TryMatch("private-vault.1", out _));
        Assert.False(registry.TryMatch("presence-vault.1", out _));

        Assert.True(registry.TryMatch("private-shared.1", out _));
        Assert.True(registry.TryMatch("private-encrypted-shared.1", out _));
        Assert.True(registry.TryMatch("presence-shared.1", out _));
    }

    private static ClaimsPrincipal AuthenticatedUser(string id) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], "Test"));

    private sealed record AllowedSlug(string Value);

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Activated via DI by BroadcastChannelRegistry.")]
    private sealed class RoomBroadcastChannel(AllowedSlug allowed) : IBroadcastChannel
    {
        public Task<object?> JoinAsync(
            ClaimsPrincipal user,
            IReadOnlyDictionary<string, string> parameters,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<object?>(parameters["slug"] == allowed.Value);
    }
}

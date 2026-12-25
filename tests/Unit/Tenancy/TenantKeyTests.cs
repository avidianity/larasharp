using Larasharp.Framework.Foundation;
using Larasharp.Framework.Tenancy;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenantKeyTests
{
    private const string Value = "tk_0123456789abcdef0123456789abcdef01234567";

    [Theory]
    [InlineData("/webhooks/" + Value, 1)]
    [InlineData("/" + Value + "/payments/paid", 1)]
    [InlineData("/webhooks/" + Value + "/" + Value, 2)]
    [InlineData("/webhooks/x" + Value, 0)]
    [InlineData("/webhooks/" + Value + "0", 0)]
    [InlineData("/webhooks/" + Value + "\n", 0)]
    [InlineData("/webhooks/tk_0123456789ABCDEF0123456789abcdef01234567", 0)]
    [InlineData("/webhooks/acme", 0)]
    [InlineData("", 0)]
    public void KeyIsAWholeSegment(string path, int expected) =>
        Assert.Equal(Enumerable.Repeat(Value, expected), TenantKey.Read(path));

    [Fact]
    public void OnlyTheSocketEndpointAcceptsKeysForSockets()
    {
        Assert.Equal(TenantKeyPurpose.WebSocket, TenantKey.PurposeOf(new Endpoint(null, new EndpointMetadataCollection(new ScopeSocketMetadata()), null)));
        Assert.Equal(TenantKeyPurpose.Webhook, TenantKey.PurposeOf(new Endpoint(null, EndpointMetadataCollection.Empty, null)));
        Assert.Equal(TenantKeyPurpose.Webhook, TenantKey.PurposeOf(null));
    }

    [Fact]
    public void NewKeysDifferAndCanBeRead()
    {
        var keys = Enumerable.Range(0, 100).Select(static _ => TenantKey.NewValue()).ToArray();

        Assert.Equal(keys.Length, keys.Distinct().Count());
        Assert.All(keys, static key => Assert.Equal([key], TenantKey.Read("/" + key)));
    }
}

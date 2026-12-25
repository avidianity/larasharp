using Larasharp.Framework.Tenancy;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenantKeyTests
{
    private const string Value = "tk_0123456789abcdef0123456789abcdef01234567";

    [Theory]
    [InlineData("/webhooks/" + Value, true)]
    [InlineData("/" + Value + "/payments/paid", true)]
    [InlineData("/webhooks/" + Value + "/" + Value, false)]
    [InlineData("/webhooks/x" + Value, false)]
    [InlineData("/webhooks/" + Value + "0", false)]
    [InlineData("/webhooks/" + Value + "\n", false)]
    [InlineData("/webhooks/tk_0123456789ABCDEF0123456789abcdef01234567", false)]
    [InlineData("/webhooks/acme", false)]
    [InlineData("", false)]
    public void RequestHasAKeyOnlyInOneWholeSegment(string path, bool expected)
    {
        var context = new DefaultHttpContext { Request = { Path = path } };

        Assert.Equal(expected ? (Value, TenantKeyPurpose.Webhook) : null, TenantKey.Read(context));
    }

    [Fact]
    public void NewKeysDifferAndCanBeRead()
    {
        var keys = Enumerable.Range(0, 100).Select(static _ => TenantKey.NewValue()).ToArray();

        Assert.Equal(keys.Length, keys.Distinct().Count());
        Assert.All(keys, static key => Assert.Equal(key, TenantKey.Read(new DefaultHttpContext { Request = { Path = "/" + key } })?.Value));
    }
}

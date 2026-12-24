using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Databases;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenantIdentityTests
{
    [Fact]
    public void CodeFollowsThePattern()
    {
        string[] valid = ["ab", "acme-2", "a234567890123456789012345678901"];
        string?[] invalid =
        [
            "a2345678901234567890123456789012", "a", "2acme", "-acme", "Acme", "ac me", "acme\n", "acme\"; drop database x", "açme", null,
        ];
        Assert.All(valid, static code => Assert.True(Tenant.IsValidCode(code)));
        Assert.All(invalid, static code => Assert.False(Tenant.IsValidCode(code)));
    }

    [Fact]
    public void EveryStatusHasOneStoredForm()
    {
        foreach (var status in Enum.GetValues<TenantStatus>())
            Assert.Equal(status, Tenant.ParseStatus(Tenant.StatusToString(status)));
        Assert.Throws<InvalidDataException>(() => Tenant.ParseStatus("deleted"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Tenant.StatusToString((TenantStatus)99));
    }

    [Theory]
    [InlineData("acme.example.com", "acme.example.com")]
    [InlineData("ACME.Example.COM", "acme.example.com")]
    [InlineData("acme.example.com:8443", "acme.example.com")]
    [InlineData("acme.example.com.", "acme.example.com")]
    [InlineData("acme.example.com.:443", "acme.example.com")]
    [InlineData("MÜNCHEN.example", "xn--mnchen-3ya.example")]
    [InlineData("xn--mnchen-3ya.example", "xn--mnchen-3ya.example")]
    [InlineData("localhost", "localhost")]
    [InlineData("127.0.0.1:5000", "127.0.0.1")]
    [InlineData("acme..example.com", null)]
    [InlineData("acme.example.com..", null)]
    [InlineData(".example.com", null)]
    [InlineData("-acme.example.com", null)]
    [InlineData("ac_me.example.com", null)]
    [InlineData("acme.example.com/path", null)]
    [InlineData("acme.example.com\n", null)]
    [InlineData("[::1]:80", null)]
    [InlineData("*.example.com", null)]
    [InlineData(" ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void HostnameHasOneNormalForm(string? value, string? expected) => Assert.Equal(expected, TenantHostname.TryNormalize(value));

    [Fact]
    public void LongHostnamesAreRefused()
    {
        var longest = string.Join('.', Enumerable.Repeat(new string('a', 62), 4));
        Assert.Null(TenantHostname.TryNormalize(new string('a', 64) + ".example"));
        Assert.Equal(longest, TenantHostname.TryNormalize(longest));
        Assert.Null(TenantHostname.TryNormalize(longest + ".abcd"));
        Assert.Null(TenantHostname.TryNormalize(new string('a', 5000)));
        Assert.Throws<ArgumentException>(() => TenantHostname.Normalize("a b"));
    }

    [Fact]
    public void DatabaseNameIsThePrefixAndTheCode()
    {
        Assert.Equal("tenant_acme_2", TenantDatabaseName.Build("tenant_", "acme-2"));
        Assert.Throws<ArgumentException>(() => TenantDatabaseName.Build("tenant_", "Acme"));
        Assert.Throws<ArgumentException>(() => TenantDatabaseName.Validate("tenant\"_x"));
        Assert.Throws<ArgumentException>(() => TenantDatabaseName.Validate("../tenant"));
        Assert.Throws<ArgumentException>(() => TenantDatabaseName.Validate(new string('a', 64)));
        Assert.Equal(new string('a', 63), TenantDatabaseName.Validate(new string('a', 63)));
    }
}

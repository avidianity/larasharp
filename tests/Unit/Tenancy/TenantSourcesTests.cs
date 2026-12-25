using Larasharp.Framework.Tenancy.Resolvers;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Reads the values that can name a tenant from the headers of a request.</summary>
public sealed class TenantSourcesTests
{
    [Theory]
    [InlineData("Bearer abc", "abc")]
    [InlineData("bearer  abc ", "abc")]
    [InlineData("Bearer ", null)]
    [InlineData("Basic abc", null)]
    [InlineData("abc", null)]
    [InlineData(null, null)]
    public void BearerTokenFollowsTheRulesOfTheGuards(string? value, string? expected) =>
        Assert.Equal(expected, TenantSources.FindBearerToken(new HeaderDictionary { ["Authorization"] = value }));

    [Fact]
    public void OriginGivesOneNormalizedHostname()
    {
        Assert.Equal("aa.example.com", HostnameOf("https://aa.example.com"));
        Assert.Equal("aa.example.com", HostnameOf("http://AA.Example.com:8080"));
        Assert.Equal("xn--bcher-kva.example", HostnameOf("https://bücher.example"));
        string?[] useless = ["null", "", "aa.example.com", "capacitor://aa.example.com", "https://aa.example.com, https://bb.example.com", "https://[::1]", null];
        Assert.All(useless, static value => Assert.Null(HostnameOf(value)));
    }

    [Fact]
    public void SecondOriginHeaderMakesBothUseless() =>
        Assert.Null(TenantSources.FindOriginHostname(new HeaderDictionary
        {
            ["Origin"] = new StringValues(["https://aa.example.com", "https://bb.example.com"]),
        }));

    [Fact]
    public void CodeComesFromTheConfiguredHeaderOnly()
    {
        var headers = new HeaderDictionary { ["X-Customer"] = "aa", ["X-Two"] = new StringValues(["aa", "bb"]), ["X-Joined"] = "aa, bb" };
        Assert.True(TenantSources.TryReadCode(headers, "x-customer", out var code));
        Assert.Equal("aa", code);
        foreach (var name in (string?[])[null, "X-Other"])
        {
            Assert.True(TenantSources.TryReadCode(headers, name, out var none));
            Assert.Null(none);
        }

        Assert.False(TenantSources.TryReadCode(headers, "X-Two", out _));
        Assert.False(TenantSources.TryReadCode(headers, "X-Joined", out _));
    }

    private static string? HostnameOf(string? origin) => TenantSources.FindOriginHostname(new HeaderDictionary { ["Origin"] = origin });
}

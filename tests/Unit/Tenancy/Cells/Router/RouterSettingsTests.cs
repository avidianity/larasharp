using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

public sealed class RouterSettingsTests
{
    [Fact]
    public void SettingsHaveTheNamesOfTheApplication()
    {
        var settings = RouterApp.SettingsWith(
            ("TENANCY_CENTRAL_HOSTS", "admin.example.com"),
            ("TENANCY_SHARED_HOSTS", "api.example.com"),
            ("TENANCY_HEADER", "X-Customer"),
            ("FILESYSTEM_URL", "https://files.example.com/files/"),
            ("ROUTER_TLS_PROXIES", "10.0.0.0/24,::1"),
            ("ROUTER_STOP_LIMIT_SECONDS", "60"));

        Assert.Equal(("127.0.0.1", "router"), (settings.Central.Host, settings.Central.Username));
        Assert.True(settings.Tenancy.IsCentralHost("ADMIN.example.com:443"));
        Assert.True(settings.Tenancy.IsSharedHost("api.example.com"));
        Assert.Equal("X-Customer", settings.Tenancy.Header);
        Assert.Equal("https://files.example.com/files/", settings.FileOrigin?.AbsoluteUri);
        Assert.Equal([IPNetwork.Parse("10.0.0.0/24"), IPNetwork.Parse("::1/128")], settings.Proxies);
        Assert.Equal((TimeSpan.Zero, TimeSpan.FromSeconds(60)), (settings.StopDelay, settings.StopLimit));
    }

    [Fact]
    public void OnlyTheDatabaseIsRequiredWithoutASharedHost()
    {
        var settings = RouterApp.SettingsWith(("ROUTER_STOP_DELAY_SECONDS", " "));

        Assert.Null(settings.FileOrigin);
        Assert.Empty(settings.Proxies);
        Assert.Equal((TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)), (settings.StopDelay, settings.StopLimit));
    }

    [Theory]
    [InlineData("TENANCY_SHARED_HOSTS", "api.example.com", "FILESYSTEM_URL is required. Set it in the environment")]
    [InlineData("DB_PORT", "none", "DB_PORT")]
    [InlineData("DB_HOST", "", "DB_HOST is required. Set it in the environment")]
    [InlineData("DB_CONNECTION", "sqlite", "DB_CONNECTION=pgsql")]
    [InlineData("ROUTER_TLS_PROXIES", "proxy.internal", "ROUTER_TLS_PROXIES is missing or wrong. Set it in the environment")]
    [InlineData("ROUTER_STOP_DELAY_SECONDS", "-1", "ROUTER_STOP_DELAY_SECONDS")]
    [InlineData("ROUTER_STOP_LIMIT_SECONDS", "3601", "ROUTER_STOP_LIMIT_SECONDS")]
    public void WrongSettingIsNamed(string name, string value, string expected) =>
        Assert.Contains(expected, Assert.Throws<TenancyException>(() => RouterApp.SettingsWith((name, value))).Message, StringComparison.Ordinal);

    /// <summary>The application refuses the same addresses, because a link must start with exactly this one.</summary>
    [Theory]
    [InlineData("http://files.example.com/files/")]
    [InlineData("https://files.example.com/files")]
    [InlineData("https://user:pass@files.example.com/files/")]
    [InlineData("https://files.example.com/files/?a=1")]
    [InlineData("https://files.example.com/files/#fragment")]
    public void FileAddressFollowsTheRulesOfTheApplication(string address) =>
        Assert.Contains("FILESYSTEM_URL", Assert.Throws<TenancyException>(
            () => RouterApp.SettingsWith(("TENANCY_SHARED_HOSTS", "api.example.com"), ("FILESYSTEM_URL", address))).Message, StringComparison.Ordinal);
}

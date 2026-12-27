using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control;

public sealed class ControlSettingsTests
{
    private const string Password = "p@ss:word/1";
    private const string Address = "postgresql://control:p%40ss%3Aword%2F1@east.internal:5433";

    public static TheoryData<string> WrongAddresses =>
    [
        "topsecret",
        "https://control:topsecret@east.internal:5432",
        "postgresql://control:topsecret@east.internal",
        "postgresql://control:topsecret@east.internal:5432/acme",
        "postgresql://control:topsecret@east.internal:5432?sslmode=disable",
        "postgresql://control:top:secret@east.internal:5432",
        "postgresql://topsecret@east.internal:5432",
        "postgresql://east.internal:5432",
    ];

    [Fact]
    public void EachServerHasItsOwnLogin()
    {
        var servers = Read(("CONTROL_SERVER_EAST", Address)).Servers;

        var east = servers.Open("EAST.internal:5433", "acme");

        Assert.Equal(("east.internal", 5433, "acme", "control"), (east.Host, east.Port, east.Database, east.Username));
        Assert.Equal(Password, east.Password.Reveal());
        Assert.Equal("require", east.SslMode);
        Assert.Equal(("central.internal", "postgres"), (servers.Open(null).Host, servers.Open(null).Database));
        Assert.Equal("owner", servers.Open("Central.internal:5432").Username);
    }

    [Fact]
    public void ASettingForTheCentralServerWinsOnlyWhenACellNamesTheServer()
    {
        var servers = Read(("CONTROL_SERVER_MAIN", "postgres://other:secret@central.internal:5432/")).Servers;

        Assert.Equal("other", servers.Open("central.internal:5432").Username);
        Assert.Equal("owner", servers.Open(null).Username);
    }

    [Fact]
    public void AnUnknownServerNamesTheMissingSetting()
    {
        var error = Assert.Throws<TenancyException>(() => Read().Servers.Open("west.internal:5432"));

        Assert.Contains("'west.internal:5432'", error.Message, StringComparison.Ordinal);
        Assert.Contains("CONTROL_SERVER_<NAME>=", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(WrongAddresses))]
    public void AWrongAddressIsRefusedWithoutItsValue(string value)
    {
        var error = Assert.Throws<TenancyException>(() => Read(("CONTROL_SERVER_EAST", value)));

        Assert.Contains("CONTROL_SERVER_EAST", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TwoLoginsForOneServerAreRefused() =>
        Assert.Contains("east.internal:5433", Assert.Throws<TenancyException>(
            () => Read(("CONTROL_SERVER_A", Address), ("CONTROL_SERVER_B", Address))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("DB_CONNECTION", "sqlite", "DB_CONNECTION=pgsql")]
    [InlineData("DB_PORT", "none", "DB_PORT must be a whole number. Set it in the environment")]
    [InlineData("DB_HOST", "", "DB_HOST is required. Set it in the environment")]
    public void TheCentralDatabaseMustBeComplete(string name, string value, string expected) =>
        Assert.Contains(expected, Assert.Throws<TenancyException>(() => Read((name, value))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("TENANCY_SHARED_HOSTS", "not a host", "TENANCY_SHARED_HOSTS")]
    [InlineData("TENANCY_DB_PORT", "none", "TENANCY_DB_PORT is wrong.")]
    public void AWrongSettingOfTheApplicationIsNamed(string name, string value, string expected) =>
        Assert.Contains(expected, Assert.Throws<TenancyException>(() => Read((name, value))).Message, StringComparison.Ordinal);

    [Fact]
    public void TheReservedHostnamesAreOptional()
    {
        Assert.False(Read().Tenancy.IsReservedHost("api.example"));
        Assert.True(Read(("TENANCY_SHARED_HOSTS", "API.example, other.example")).Tenancy.IsReservedHost("api.example"));
    }

    [Fact]
    public void MissingSettingsAreNamed() =>
        Assert.Contains("DB_HOST", Assert.Throws<TenancyException>(
            () => ControlSettings.From(new Dictionary<string, string>(StringComparer.Ordinal))).Message, StringComparison.Ordinal);

    [Fact]
    public void ASecretStaysHiddenInText()
    {
        var settings = Read(("CELL_PASSWORD", "hidden"), ("EMPTY", ""));

        Assert.Equal("hidden", settings.FindSecret("CELL_PASSWORD")!.Reveal());
        Assert.DoesNotContain("hidden", settings.FindSecret("CELL_PASSWORD")!.ToString(), StringComparison.Ordinal);
        Assert.Null(settings.FindSecret("EMPTY"));
        Assert.Null(settings.FindSecret("OTHER"));
    }

    [Fact]
    public void ThePasswordOfACellHasItsOwnSetting()
    {
        var settings = Read(("CONTROL_CELL_CELL_EAST_1_PASSWORD", "hidden"));

        Assert.Equal("hidden", settings.CellPassword("cell-east-1").Reveal());
        Assert.Contains(
            "Set CONTROL_CELL_CELL_B_PASSWORD.", Assert.Throws<TenancyException>(() => settings.CellPassword("cell-b")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordsKeepTheirOuterSpaces()
    {
        var settings = Read(("CELL_PASSWORD", "  secret  "), ("CONTROL_SERVER_EAST", "postgresql://control:%20secret%20@east.internal:5433"));
        Assert.Equal("  secret  ", settings.FindSecret("CELL_PASSWORD")!.Reveal());
        Assert.Equal(" secret ", settings.Servers.Open("east.internal:5433").Password.Reveal());
    }

    private static ControlSettings Read(params (string Name, string Value)[] changes)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DB_HOST"] = "central.internal",
            ["DB_PORT"] = "5432",
            ["DB_DATABASE"] = "central",
            ["DB_USERNAME"] = "owner",
            ["DB_PASSWORD"] = "hidden",
            ["DB_SSLMODE"] = "require",
        };
        foreach (var (name, value) in changes)
            values[name] = value;
        return ControlSettings.From(values);
    }
}

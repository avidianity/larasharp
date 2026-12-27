using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Core;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells;

/// <summary>Two cells can compare their keys without seeing them.</summary>
public sealed class KeyFingerprintsTests
{
    [Fact]
    public void SameKeyHasTheSameFingerprintOnlyInTheSameSetting()
    {
        var (first, second) = (NewKey(), NewKey());
        var before = Read($"APP_KEY={first}")["APP_KEY"];
        var after = Read($"APP_KEY={second}\nAPP_PREVIOUS_KEYS={first}\nBROADCAST_WEBSOCKET_SECRET={first}");

        Assert.Equal(before.Single(), after["APP_KEY"][1]);
        Assert.Equal(2, after["APP_KEY"].Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(before.Single(), after["BROADCAST_WEBSOCKET_SECRET"]);
        Assert.Matches("^[0-9a-f]{32}$", before.Single());
    }

    /// <summary>A generated file key differs between processes, so it says nothing about the cell.</summary>
    [Fact]
    public void MissingAndGeneratedKeysAreLeftOut() =>
        Assert.Equal(["APP_KEY", "BROADCAST_WEBSOCKET_SECRET"], Read($"APP_KEY={NewKey()}").Keys);

    [Fact]
    public void AsymmetricKeysAreComparedByTheirPublicPart()
    {
        using var rsa = RSA.Create(2048);
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = OneLine(rsa.ExportPkcs8PrivateKeyPem());
        var current = Read($"JWT_ALGORITHM=RS256\nJWT_PRIVATE_KEY=\"{pem}\"\nOAUTH_PRIVATE_KEY=\"{pem}\"\nOAUTH_NEXT_KEY={Convert.ToBase64String(curve.ExportPkcs8PrivateKey())}");
        var next = Read($"OAUTH_PRIVATE_KEY={Convert.ToBase64String(curve.ExportPkcs8PrivateKey())}\nOAUTH_PREVIOUS_KEYS={Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo())}");

        Assert.Single(current["JWT_PRIVATE_KEY"]);
        Assert.Equal(current["OAUTH_PRIVATE_KEY"].Reverse(), next["OAUTH_PRIVATE_KEY"]);
    }

    [Theory]
    [InlineData("OAUTH_PRIVATE_KEY", "wrong", "OAUTH_PRIVATE_KEY, OAUTH_NEXT_KEY, or OAUTH_PREVIOUS_KEYS is invalid. Correct it in the environment of the cell.")]
    [InlineData("JWT_SECRET", "short", "is invalid. Correct it in the environment of the cell.")]
    public void WrongKeyIsNamedButNotShown(string setting, string value, string message)
    {
        var error = Assert.Throws<TenancyException>(() => Read($"{setting}={value}"));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Contains(setting, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WebSocketSecretChangedInSettingsStoreChangesFingerprint()
    {
        using var fixture = new Fixture();
        var first = ApplicationOptions.Load(fixture.PathName);
        first.Settings.Change<BroadcastOptions>(static (broadcast, _) => broadcast with
        {
            WebSocket = broadcast.WebSocket with { Secret = new Secret("cell-secret-one") },
        });
        var second = ApplicationOptions.Load(fixture.PathName);
        second.Settings.Change<BroadcastOptions>(static (broadcast, _) => broadcast with
        {
            WebSocket = broadcast.WebSocket with { Secret = new Secret("cell-secret-two") },
        });

        var firstMap = KeyFingerprints.Of(first).ToDictionary(static key => key.Setting, static key => key.Fingerprints, StringComparer.Ordinal);
        var secondMap = KeyFingerprints.Of(second).ToDictionary(static key => key.Setting, static key => key.Fingerprints, StringComparer.Ordinal);

        Assert.NotEqual(firstMap["BROADCAST_WEBSOCKET_SECRET"].Single(), secondMap["BROADCAST_WEBSOCKET_SECRET"].Single());
    }

    private static string NewKey() => "base64:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static string OneLine(string pem) => pem.ReplaceLineEndings("\\n");

    private static Dictionary<string, IReadOnlyList<string>> Read(string settings)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, settings + "\n");
        return KeyFingerprints.Of(ApplicationOptions.Load(fixture.PathName)).ToDictionary(static key => key.Setting, static key => key.Fingerprints, StringComparer.Ordinal);
    }
}

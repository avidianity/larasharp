using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.OAuth;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed class KeyRotationTests
{
    [Theory]
    [InlineData("--rotate")]
    [InlineData("--show")]
    public async Task RotationKeepsTheKindOfTheKey(string option)
    {
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var current = Convert.ToBase64String(curve.ExportPkcs8PrivateKey());
        using var workspace = Workspace(current);

        var (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys", option);

        Assert.True(exitCode == 0, output);
        var lines = option == "--show" ? output.Split('\n') : await File.ReadAllLinesAsync(workspace.PathOf(".env"), OAuthTestApp.Token);
        var keys = SigningKeys.Load(new OAuthOptions
        {
            PrivateKey = new Secret(Variable(lines, "OAUTH_PRIVATE_KEY")),
            PreviousKeys = [Variable(lines, "OAUTH_PREVIOUS_KEYS")],
        });
        Assert.Equal(Larasharp.Framework.Authentication.JwtAlgorithm.ES256, keys.Algorithm);
        Assert.Equal(SigningKeys.PublicKeyOf(current), Variable(lines, "OAUTH_PREVIOUS_KEYS"));
        Assert.NotEqual(current, Variable(lines, "OAUTH_PRIVATE_KEY"));
    }

    [Fact]
    public async Task RotationThatCannotStartLeavesTheFileAlone()
    {
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var workspace = Workspace(Convert.ToBase64String(curve.ExportPkcs8PrivateKey()));
        var before = await File.ReadAllTextAsync(workspace.PathOf(".env"), OAuthTestApp.Token);
        Assert.NotEqual(0, (await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys", "--rotate")).ExitCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.PathOf(".env"), OAuthTestApp.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServersTrustEachOtherDuringEveryStepOfARotation(bool inSecretManager)
    {
        using var workspace = Workspace(SigningKeys.Generate());
        var before = Keys(workspace);
        await StepAsync("--prepare");
        var prepared = Keys(workspace);
        await StepAsync("--activate");
        var activated = Keys(workspace);

        Assert.Equal(before.Active.KeyId, prepared.Active.KeyId);
        Assert.Contains(activated.Active.KeyId, prepared.All.Select(key => key.KeyId));
        Assert.NotEqual(prepared.Active.KeyId, activated.Active.KeyId);
        Assert.Equal(2, activated.All.Count());
        foreach (var (signer, reader) in new[] { (before, prepared), (prepared, before), (prepared, activated), (activated, prepared) })
            Assert.NotNull(Issuer(reader).Read(Issuer(signer).Issue(Grant, ["a"]), out _));

        async Task StepAsync(string step)
        {
            string[] arguments = inSecretManager ? ["oauth:keys", step, "--show"] : ["oauth:keys", step];
            var (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, arguments).ConfigureAwait(false);
            Assert.True(exitCode == 0, output);
            if (inSecretManager)
                workspace.WriteOwnerOnly(".env", await File.ReadAllTextAsync(workspace.PathOf(".env"), OAuthTestApp.Token).ConfigureAwait(false) + output);
        }
    }

    [Fact]
    public async Task StepsOutOfOrderAreRefused()
    {
        using var workspace = Workspace(SigningKeys.Generate());
        await RefusedAsync("--prepare first", "--activate");
        await RefusedAsync("only one", "--prepare", "--activate");
        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys", "--prepare")).ExitCode);
        await RefusedAsync("already set", "--prepare");
        await RefusedAsync("already set", "--rotate");
        await RefusedAsync("already set", "--show");
        var (_, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "config:show");
        Assert.DoesNotContain(Variable(await File.ReadAllLinesAsync(workspace.PathOf(".env"), OAuthTestApp.Token), "OAUTH_NEXT_KEY"), output, StringComparison.Ordinal);

        using var empty = Workspace(string.Empty);
        var (exitCode, message) = await OAuthTestApp.ConsoleAsync(empty.Root, "oauth:keys", "--prepare");
        Assert.Equal(1, exitCode);
        Assert.Contains("oauth:keys", message, StringComparison.Ordinal);
        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(empty.Root, "oauth:keys", "--rotate")).ExitCode);

        async Task RefusedAsync(string reason, params string[] options)
        {
            var (code, text) = await OAuthTestApp.ConsoleAsync(workspace.Root, ["oauth:keys", .. options]).ConfigureAwait(false);
            Assert.Equal(1, code);
            Assert.Contains(reason, text, StringComparison.Ordinal);
        }
    }

    private static Grant Grant { get; } = new("grant", "client", "alice", ["a"], OAuthTestApp.Api, IsRefreshable: false);

    private static AccessTokenIssuer Issuer(SigningKeys keys) =>
        new(new OAuthOptions { Issuer = OAuthTestApp.Issuer }, keys, TimeProvider.System);

    /// <summary>Loads the keys that a server gets when it starts with the current environment file.</summary>
    private static SigningKeys Keys(TempWorkspace workspace)
    {
        var lines = File.ReadAllLines(workspace.PathOf(".env")).Prepend("OAUTH_NEXT_KEY=").Prepend("OAUTH_PREVIOUS_KEYS=").ToArray();
        return SigningKeys.Load(new OAuthOptions
        {
            PrivateKey = new Secret(Variable(lines, "OAUTH_PRIVATE_KEY")),
            NextKey = new Secret(Variable(lines, "OAUTH_NEXT_KEY")),
            PreviousKeys = Variable(lines, "OAUTH_PREVIOUS_KEYS").Split(',', StringSplitOptions.RemoveEmptyEntries),
        });
    }

    private static TempWorkspace Workspace(string key)
    {
        var workspace = new TempWorkspace("oauth-");
        var lines = OAuthTestApp.Environment(workspace, postgres: null).Split('\n')
            .Where(line => !line.StartsWith("OAUTH_PRIVATE_KEY", StringComparison.Ordinal));
        workspace.WriteOwnerOnly(".env", string.Join('\n', lines) + $"\nOAUTH_PRIVATE_KEY={key}\n");
        return workspace;
    }

    private static string Variable(string[] lines, string name) =>
        lines.Last(line => line.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..].Trim().Trim('"');
}

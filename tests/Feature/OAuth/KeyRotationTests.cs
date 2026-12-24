using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Commands;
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

    [Fact]
    public async Task ChangeWaitsForTheLockAndGivesUpWithAClearMessage()
    {
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var workspace = Workspace(Convert.ToBase64String(curve.ExportPkcs8PrivateKey()));
        var file = new SigningKeyFile(workspace.Root);
        var before = await File.ReadAllTextAsync(workspace.PathOf(".env"), OAuthTestApp.Token);
        var held = await SigningKeyLock.AcquireAsync(workspace.Root, TimeSpan.Zero, OAuthTestApp.Token);

        var error = await Assert.ThrowsAsync<IOException>(() =>
            file.ChangeAsync(keys => keys.Prepare(), OAuthTestApp.Token, TimeSpan.FromMilliseconds(100)));
        Assert.Contains("Another command is changing the signing keys", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.PathOf(".env"), OAuthTestApp.Token));

        var waiting = file.ChangeAsync(keys => keys.Prepare(), OAuthTestApp.Token);
        await held.DisposeAsync();
        await waiting.ConfigureAwait(true);
        Assert.NotNull(Keys(workspace).Others.SingleOrDefault());
    }

    [Fact]
    public async Task LockFileOfACrashedRunBlocksNothing()
    {
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var workspace = Workspace(Convert.ToBase64String(curve.ExportPkcs8PrivateKey()));
        await File.WriteAllTextAsync(workspace.PathOf(SigningKeyLock.FileName), "left behind", OAuthTestApp.Token);
        var (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys", "--rotate");
        Assert.True(exitCode == 0, output);
    }

    [Fact]
    public async Task SimultaneousRotationsKeepEveryKey()
    {
        const int Runs = 6;
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var workspace = Workspace(Convert.ToBase64String(curve.ExportPkcs8PrivateKey()));

        var results = await Task.WhenAll(Enumerable.Range(0, Runs)
            .Select(_ => Task.Run(() => OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys", "--rotate"))));

        Assert.All(results, result => Assert.True(result.ExitCode == 0, result.Output));
        var lines = await File.ReadAllLinesAsync(workspace.PathOf(".env"), OAuthTestApp.Token);
        Assert.Equal(Runs, Variable(lines, "OAUTH_PREVIOUS_KEYS").Split(',').Length);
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

    private static OAuthOptions Options { get; } = new() { Issuer = OAuthTestApp.Issuer };

    private static Grant Grant { get; } = new("grant", "client", "alice", ["a"], OAuthTestApp.Api, IsRefreshable: false);

    private static AccessTokenIssuer Issuer(SigningKeys keys) =>
        new(Options, new OAuthAddresses(Options), keys, TimeProvider.System);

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

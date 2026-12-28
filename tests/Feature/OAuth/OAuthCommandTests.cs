using Larasharp.Framework.Console;
using Larasharp.Framework.OAuth.Commands;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.OAuth;
using System.Text.RegularExpressions;
using Xunit;

namespace Larasharp.Tests.Feature.OAuth;

public sealed partial class OAuthCommandTests
{
    [Fact]
    public void DatabaseSetupChangesOnlyTheJournalMode()
    {
        using var workspace = new TempWorkspace("oauth-WAL-");
        var environment = OAuthTestApp.DatabaseEnvironment(workspace);
        Assert.Contains("DB_JOURNAL_MODE=DELETE", environment, StringComparison.Ordinal);
        Assert.Contains($"DB_DATABASE={workspace.Root}", environment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstallCreatesTheMigrationAndKeyOnce()
    {
        using var workspace = Workspace();
        var (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:install");
        Assert.Equal(0, exitCode);
        Assert.Contains("Created database/migrations/sqlite/", output, StringComparison.Ordinal);
        Assert.Contains("OAuth signing key written to .env.", output, StringComparison.Ordinal);
        var key = Variable(workspace, "OAUTH_PRIVATE_KEY");

        (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:install");
        Assert.Equal(0, exitCode);
        Assert.Contains("already exists", output, StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(workspace.PathOf("database/migrations/sqlite")));
        Assert.Equal(key, Variable(workspace, "OAUTH_PRIVATE_KEY"));

        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(workspace.Root, "migrate")).ExitCode);
        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(workspace.Root, "migrate:rollback", "--force")).ExitCode);
        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(workspace.Root, "migrate")).ExitCode);
    }

    [Fact]
    public async Task KeysRotateAndStayMaskedInConfigurationOutput()
    {
        using var workspace = Workspace();
        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys")).ExitCode);
        var first = Variable(workspace, "OAUTH_PRIVATE_KEY");
        var (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys");
        Assert.Equal(1, exitCode);
        Assert.Contains("--rotate", output, StringComparison.Ordinal);

        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys", "--rotate")).ExitCode);
        var second = Variable(workspace, "OAUTH_PRIVATE_KEY");
        Assert.NotEqual(first, second);
        Assert.Equal(SigningKeys.PublicKeyOf(first), Variable(workspace, "OAUTH_PREVIOUS_KEYS"));

        (_, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys", "--show");
        Assert.Contains($"OAUTH_PREVIOUS_KEYS={SigningKeys.PublicKeyOf(second)},{SigningKeys.PublicKeyOf(first)}", output, StringComparison.Ordinal);
        Assert.DoesNotContain(second, output, StringComparison.Ordinal);
        Assert.Equal(second, Variable(workspace, "OAUTH_PRIVATE_KEY"));

        (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "config:show");
        Assert.Equal(0, exitCode);
        Assert.DoesNotContain(second, output, StringComparison.Ordinal);
        Assert.DoesNotContain(SigningKeys.PublicKeyOf(first), output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClientsAreCreatedListedRevokedAndPurged()
    {
        using var workspace = Workspace();
        await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:install");
        await OAuthTestApp.ConsoleAsync(workspace.Root, "migrate");

        var (exitCode, output) = await OAuthTestApp.ConsoleAsync(
            workspace.Root, "oauth:client", "Portal", "--redirect=https://portal.example.com/callback");
        Assert.Equal(0, exitCode);
        Assert.Contains("Client secret: ", output, StringComparison.Ordinal);
        var secret = output.Split("Client secret: ")[1].Split('\n')[0].Trim();
        var id = Id().Match(output).Groups["id"].Value;

        (_, output) = await OAuthTestApp.ConsoleAsync(
            workspace.Root, "oauth:client", "CLI", "--public", "--first-party", "--redirect=http://127.0.0.1/callback");
        Assert.DoesNotContain("Client secret", output, StringComparison.Ordinal);
        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(
            workspace.Root, "oauth:client", "Worker", "--credentials", "--scope=orders:read")).ExitCode);
        (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:client", "Bad", "--redirect=http://portal.example.com");
        Assert.Equal(1, exitCode);
        Assert.Contains("not an allowed redirect URI", output, StringComparison.Ordinal);

        Assert.Equal(0, (await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:revoke", id)).ExitCode);
        Assert.Equal(1, (await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:revoke", "missing")).ExitCode);
        (_, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:clients");
        Assert.Matches($@"{id}.*Portal.*confidential.*revoked", output);
        Assert.Matches(@"CLI.*public.*active", output);
        Assert.Matches(@"Worker.*client_credentials.*active", output);
        Assert.DoesNotContain(secret, output, StringComparison.Ordinal);

        (exitCode, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:purge");
        Assert.True(exitCode == 0, output);
    }

    [Fact]
    public async Task KeyCommandsExplainAMissingEnvironmentFile()
    {
        var app = await OAuthTestApp.StartAsync();
        await using var appLifetime = app.ConfigureAwait(true);
        File.Delete(Path.Combine(app.Root, ".env"));
        var runner = new ConsoleCommandRunner([typeof(OAuthKeysCommand), typeof(OAuthInstallCommand)]);

        var keys = await runner.CallAsync("oauth:keys", [], app.Web.Services, cancellationToken: OAuthTestApp.Token);
        Assert.Equal(1, keys.ExitCode);
        Assert.Contains("--show", keys.Error, StringComparison.Ordinal);
        var install = await runner.CallAsync("oauth:install", [], app.Web.Services, cancellationToken: OAuthTestApp.Token);
        Assert.Equal(0, install.ExitCode);
        Assert.Contains("oauth:keys --show", install.Output + install.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OAUTH_NEXT_KEY")]
    [InlineData("OAUTH_PREVIOUS_KEYS")]
    public async Task IncompleteKeysGiveOneRepairInstruction(string name)
    {
        using var workspace = Workspace();
        await File.AppendAllTextAsync(workspace.PathOf(".env"), $"\n{name}=broken\n", OAuthTestApp.Token);
        var (code, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:keys");
        Assert.Equal(1, code);
        const string instruction = "[ERROR] Restore OAUTH_PRIVATE_KEY or clear OAUTH_NEXT_KEY and OAUTH_PREVIOUS_KEYS before creating a new key.";
        Assert.Equal(instruction, output.Trim());
        var install = await OAuthTestApp.ConsoleAsync(workspace.Root, "oauth:install");
        Assert.Equal(1, install.ExitCode);
        Assert.EndsWith(instruction, install.Output.Trim(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "oauth:clients")]
    [InlineData("", "schedule:run")]
    [InlineData("", "about")]
    [InlineData("\nAPP_INSTANCE=cell-a", "oauth:clients")]
    [InlineData("", "oauth:keys")]
    [InlineData("", "oauth:keys", "--rotate")]
    public async Task BrokenActiveKeyStopsEveryCommandWithTheReasonAndTheRepair(string more, params string[] command)
    {
        using var workspace = Workspace();
        var broken = $"\nOAUTH_PRIVATE_KEY=broken-value{more}\n";
        await File.AppendAllTextAsync(workspace.PathOf(".env"), broken, OAuthTestApp.Token);
        var (code, output) = await OAuthTestApp.ConsoleAsync(workspace.Root, command);
        Assert.NotEqual(0, code);
        Assert.Contains("OAUTH_PRIVATE_KEY, OAUTH_NEXT_KEY, or OAUTH_PREVIOUS_KEYS is invalid.", output, StringComparison.Ordinal);
        Assert.Contains("clear all three and run 'oauth:keys'", output, StringComparison.Ordinal);
        Assert.DoesNotContain("broken-value", output, StringComparison.Ordinal);
        Assert.EndsWith(broken, await File.ReadAllTextAsync(workspace.PathOf(".env"), OAuthTestApp.Token), StringComparison.Ordinal);
    }

    private static TempWorkspace Workspace()
    {
        var workspace = new TempWorkspace("oauth-");
        var lines = OAuthTestApp.Environment(workspace, postgres: null).Split('\n');
        workspace.WriteOwnerOnly(".env", string.Join('\n', lines.Where(line => !line.StartsWith("OAUTH_PRIVATE_KEY", StringComparison.Ordinal))));
        return workspace;
    }

    private static string Variable(TempWorkspace workspace, string name) =>
        File.ReadAllLines(workspace.PathOf(".env")).Last(line => line.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..].Trim('"');

    [GeneratedRegex("Client ID: (?<id>[0-9a-z]{26})", RegexOptions.ExplicitCapture)]
    private static partial Regex Id();
}

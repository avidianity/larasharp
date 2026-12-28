using Larasharp.Framework.Bootstrap;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Encryption;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Encryption;

public sealed class KeyGenerateCommandTests : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("larasharp-keygen-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public async Task ShowFlagPrintsKeyWithoutModifyingOrRequiringEnvFile()
    {
        var showResult = await InvokeAsync("key:generate", "--show");
        Assert.Equal(0, showResult.Exit);
        var key = showResult.Output.Trim();
        Assert.StartsWith("base64:", key, StringComparison.Ordinal);
        Assert.Equal(32, Encrypter.ParseKey(key).Length);
        Assert.False(File.Exists(Path.Combine(workspace.FullName, ".env")));

        var aes128 = await InvokeAsync("key:generate", "--show", "--cipher=AES-128-GCM");
        Assert.Equal(0, aes128.Exit);
        Assert.Equal(16, Encrypter.ParseKey(aes128.Output.Trim()).Length);

        Assert.Equal(1, (await InvokeAsync("key:generate", "--show", "--cipher=UNKNOWN")).Exit);
    }

    [Fact]
    public async Task WritesReplacesAndProtectsProductionAppKeyInEnvFile()
    {
        // Missing .env without --show fails cleanly.
        Assert.Equal(1, (await InvokeAsync("key:generate")).Exit);

        var envPath = InitializeEnvFile();

        // Initial generation appends APP_KEY without leaking secret to stdout.
        var first = await InvokeAsync("key:generate");
        Assert.Equal(0, first.Exit);
        Assert.Contains("Application key set successfully.", first.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("base64:", first.Output, StringComparison.Ordinal);
        FileProtection.Check(envPath);

        var firstKey = SettingsStore.Load(envPath).Get<EncryptionOptions>().Key!.Reveal();
        Assert.StartsWith("base64:", firstKey, StringComparison.Ordinal);
        Assert.Equal(32, Encrypter.ParseKey(firstKey).Length);

        // Running again in local replaces existing APP_KEY in place without duplicating it.
        Assert.Equal(0, (await InvokeAsync("key:generate")).Exit);
        var secondKey = SettingsStore.Load(envPath).Get<EncryptionOptions>().Key!.Reveal();
        Assert.NotEqual(firstKey, secondKey);
        var envLines = await File.ReadAllLinesAsync(envPath, Token);
        Assert.Single(envLines, line => line.StartsWith("APP_KEY=", StringComparison.Ordinal));

        // Production guard blocks overwriting an existing non-empty APP_KEY unless --force is passed.
        var prodContent = (await File.ReadAllTextAsync(envPath, Token))
            .Replace("APP_ENV=local", "APP_ENV=production", StringComparison.Ordinal)
            .Replace("DB_PASSWORD=change-me", "DB_PASSWORD=prod-password", StringComparison.Ordinal);
        FileProtection.WriteOwnerOnly(envPath, prodContent, overwrite: true);

        Assert.Equal(1, (await InvokeAsync("key:generate")).Exit);
        Assert.Equal(secondKey, SettingsStore.Load(envPath).Get<EncryptionOptions>().Key!.Reveal());

        Assert.Equal(0, (await InvokeAsync("key:generate", "--force")).Exit);
        var forcedKey = SettingsStore.Load(envPath).Get<EncryptionOptions>().Key!.Reveal();
        Assert.NotEqual(secondKey, forcedKey);

        // Empty APP_KEY= in production can be populated without --force.
        var emptyProd = (await File.ReadAllTextAsync(envPath, Token))
            .Replace("APP_KEY=" + forcedKey, "APP_KEY=", StringComparison.Ordinal);
        FileProtection.WriteOwnerOnly(envPath, emptyProd, overwrite: true);
        Assert.Equal(0, (await InvokeAsync("key:generate")).Exit);
        Assert.NotNull(SettingsStore.Load(envPath).Get<EncryptionOptions>().Key);
    }

    [Fact]
    public async Task RespectsEnvCipherAndCliCipherOverride()
    {
        var envPath = InitializeEnvFile();
        var content = await File.ReadAllTextAsync(envPath, Token);
        FileProtection.WriteOwnerOnly(envPath, content + "\nAPP_CIPHER=AES-128-GCM\n", overwrite: true);

        var show = await InvokeAsync("key:generate", "--show");
        Assert.Equal(0, show.Exit);
        Assert.Equal(16, Encrypter.ParseKey(show.Output.Trim()).Length);

        Assert.Equal(0, (await InvokeAsync("key:generate")).Exit);
        var loaded = SettingsStore.Load(envPath);
        Assert.Equal("AES-128-GCM", loaded.Get<EncryptionOptions>().Cipher);
        Assert.Equal(16, Encrypter.ParseKey(loaded.Get<EncryptionOptions>().Key!.Reveal()).Length);

        var overrideResult = await InvokeAsync("key:generate", "--show", "--cipher=AES-256-CBC");
        Assert.Equal(0, overrideResult.Exit);
        Assert.Equal(32, Encrypter.ParseKey(overrideResult.Output.Trim()).Length);

        // Handles CRLF, quoted APP_KEY, malformed lines, and --show when .env has no APP_CIPHER.
        var crlfEnv = $"APP_ENV=local\r\nMALFORMED_LINE\r\nAPP_KEY=\"{Encrypter.GenerateFormattedKey()}\"\r\n";
        FileProtection.WriteOwnerOnly(envPath, crlfEnv, overwrite: true);
        Assert.Equal(0, (await InvokeAsync("key:generate", "--show")).Exit);
        Assert.Equal(0, (await InvokeAsync("key:generate")).Exit);
        var updatedCrlf = await File.ReadAllTextAsync(envPath, Token);
        Assert.Contains("\r\nAPP_KEY=base64:", updatedCrlf, StringComparison.Ordinal);
    }

    private string InitializeEnvFile()
    {
        var source = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(source, ".env.example"), Path.Combine(workspace.FullName, ".env.example"));
        EnvironmentFile.Initialize(workspace.FullName);
        return Path.Combine(workspace.FullName, ".env");
    }

    private async Task<(int Exit, string Output)> InvokeAsync(params string[] args)
    {
        var registry = CommandRegistry.Create(workspace.FullName);
        RuntimeCommands.Register(registry, Application.Configure(), workspace.FullName);
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        var code = await registry.RunAsync(args, stdout, stderr).ConfigureAwait(false);
        return (code, stdout.ToString());
    }
}

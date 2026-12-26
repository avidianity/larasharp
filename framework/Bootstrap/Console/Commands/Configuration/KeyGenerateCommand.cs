using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Encryption;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("key:generate {--show} {--force} {--cipher=}", "Set the application encryption key in .env.", Boots = false)]
internal sealed class KeyGenerateCommand(string root) : RuntimeCommand
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var envPath = Path.Combine(root, ".env");
        var show = arguments.Has("show");
        var cipherOverride = arguments.Get("cipher");

        if (show)
        {
            var showCipher = ResolveCipherForShow(envPath, cipherOverride);
            var key = Encrypter.GenerateFormattedKey(showCipher);
            await output.WriteLineAsync(key.AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        var content = EnvironmentFile.NameMissing(root, () =>
        {
            FileProtection.Check(envPath);
            return File.ReadAllText(envPath);
        });
        var envState = ReadEnvState(content);
        var effectiveCipher = string.IsNullOrWhiteSpace(cipherOverride)
            ? envState.Cipher ?? Encrypter.DefaultCipher
            : cipherOverride;

        var generatedKey = Encrypter.GenerateFormattedKey(effectiveCipher);

        if (!string.IsNullOrEmpty(envState.AppKey)
            && string.Equals(envState.AppEnv, "production", StringComparison.OrdinalIgnoreCase)
            && !arguments.Has("force"))
        {
            throw new InvalidOperationException("Application is in production and APP_KEY is already set. Pass --force to overwrite.");
        }

        var updated = EnvironmentText.Upsert(content, "APP_KEY", generatedKey);
        FileProtection.WriteOwnerOnly(envPath, updated, overwrite: true);
        await output.WriteLineAsync("Application key set successfully.".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static string ResolveCipherForShow(string envPath, string? cipherOverride)
    {
        if (!string.IsNullOrWhiteSpace(cipherOverride))
            return cipherOverride;
        if (!File.Exists(envPath))
            return Encrypter.DefaultCipher;

        FileProtection.Check(envPath);
        var envState = ReadEnvState(File.ReadAllText(envPath));
        return envState.Cipher ?? Encrypter.DefaultCipher;
    }

    private static (string? AppEnv, string? AppKey, string? Cipher) ReadEnvState(string content) =>
        (EnvironmentText.Read(content, "APP_ENV"),
            EnvironmentText.Read(content, "APP_KEY"),
            EnvironmentText.Read(content, "APP_CIPHER") is { Length: > 0 } cipher ? cipher : null);
}

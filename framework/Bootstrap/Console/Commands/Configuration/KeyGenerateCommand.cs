using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Encryption;
using System.Text;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

internal sealed class KeyGenerateCommand(string root) : RuntimeCommand("key:generate {--show} {--force} {--cipher=}")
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

        FileProtection.Check(envPath);
        var content = await File.ReadAllTextAsync(envPath, cancellationToken).ConfigureAwait(false);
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

        var updated = UpsertAppKey(content, generatedKey);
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

    private static (string? AppEnv, string? AppKey, string? Cipher) ReadEnvState(string content)
    {
        string? appEnv = null;
        string? appKey = null;
        string? cipher = null;

        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } line)
        {
            if (!TryParseEntry(line, out var name, out var value))
                continue;
            if (name.Equals("APP_ENV", StringComparison.Ordinal))
                appEnv = value;
            else if (name.Equals("APP_KEY", StringComparison.Ordinal))
                appKey = value;
            else if (name.Equals("APP_CIPHER", StringComparison.Ordinal) && value.Length > 0)
                cipher = value;
        }

        return (appEnv, appKey, cipher);
    }

    private static string UpsertAppKey(string content, string key)
    {
        var lineEnding = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var trailingNewline = content.EndsWith('\n', StringComparison.Ordinal);
        var lines = content.Split(["\r\n", "\n"], StringSplitOptions.None);
        var limit = trailingNewline && lines.Length > 0 ? lines.Length - 1 : lines.Length;
        var replaced = false;
        var builder = new StringBuilder(content.Length + key.Length + 16);

        for (var i = 0; i < limit; i++)
        {
            var line = lines[i];
            if (!replaced && TryParseEntry(line, out var name, out _) && name.Equals("APP_KEY", StringComparison.Ordinal))
            {
                builder.Append("APP_KEY=").Append(key).Append(lineEnding);
                replaced = true;
            }
            else
            {
                builder.Append(line).Append(lineEnding);
            }
        }

        if (!replaced)
            builder.Append("APP_KEY=").Append(key).Append(lineEnding);

        return builder.ToString();
    }

    private static bool TryParseEntry(string line, out string name, out string value)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#', StringComparison.Ordinal))
        {
            name = string.Empty;
            value = string.Empty;
            return false;
        }

        var separator = trimmed.IndexOf('=', StringComparison.Ordinal);
        if (separator <= 0)
        {
            name = string.Empty;
            value = string.Empty;
            return false;
        }

        name = trimmed[..separator].Trim();
        var raw = trimmed[(separator + 1)..].Trim();
        if (raw.Length >= 2 && ((raw[0] == '"' && raw[^1] == '"') || (raw[0] == '\'' && raw[^1] == '\'')))
            raw = raw[1..^1].Trim();
        value = raw;
        return true;
    }
}

using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("env:encrypt {--env=} {--key=} {--prune} {--force}", "Encrypt an environment file with AES-256-GCM.", Boots = false)]
internal sealed class EnvEncryptCommand(string root) : RuntimeCommand
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var result = EnvironmentFile.NameMissing(root, () => EnvEncryption.EncryptFile(
            root,
            environment: arguments.Get("env"),
            key: arguments.Get("key"),
            prune: arguments.Has("prune"),
            force: arguments.Has("force")));
        await output.WriteLineAsync($"Encrypted: {Path.GetFileName(result.TargetPath)}".AsMemory(), cancellationToken).ConfigureAwait(false);
        if (result.KeyGenerated)
            await output.WriteLineAsync($"Key: {result.Key}".AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

internal sealed class EnvEncryptCommand(string root) : RuntimeCommand("env:encrypt {--env=} {--key=} {--prune} {--force}")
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

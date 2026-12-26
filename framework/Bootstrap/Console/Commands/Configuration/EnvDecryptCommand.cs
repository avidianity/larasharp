using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("env:decrypt {--env=} {--key=} {--filename=} {--force}", "Decrypt an encrypted environment file with owner-only permissions.", Boots = false)]
internal sealed class EnvDecryptCommand(string root) : RuntimeCommand
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var key = arguments.Get("key") ?? Environment.GetEnvironmentVariable(EnvEncryption.KeyEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidDataException(EnvEncryption.KeyEnvironmentVariable);

        var target = EnvEncryption.DecryptFile(
            root,
            key,
            environment: arguments.Get("env"),
            filename: arguments.Get("filename"),
            force: arguments.Has("force"));
        await output.WriteLineAsync($"Decrypted: {Path.GetFileName(target)}".AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

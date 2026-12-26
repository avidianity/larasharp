using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("env:init", "Create an owner-only .env file with a fresh signing key.", Boots = false, SourceOnly = true)]
internal sealed class EnvInitCommand(string root) : RuntimeCommand
{
    public override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnvironmentFile.Initialize(root);
        return Task.CompletedTask;
    }
}

using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console.Commands.Configuration;

internal sealed class EnvInitCommand(string root) : RuntimeCommand("env:init")
{
    public override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnvironmentFile.Initialize(root);
        return Task.CompletedTask;
    }
}

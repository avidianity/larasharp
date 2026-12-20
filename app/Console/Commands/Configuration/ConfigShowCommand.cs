using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console.Commands.Configuration;

internal sealed class ConfigShowCommand(string root) : RuntimeCommand("config:show")
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = EnvironmentFile.Load(root);
        await output.WriteLineAsync($"File: {options.FileName}".AsMemory(), cancellationToken).ConfigureAwait(false);
        foreach (var pair in options.Display.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            await output.WriteLineAsync($"{pair.Key}={pair.Value}".AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

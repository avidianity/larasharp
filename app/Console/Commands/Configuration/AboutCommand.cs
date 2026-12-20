using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console.Commands.Configuration;

internal sealed class AboutCommand(string root) : RuntimeCommand("about")
{
    public override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = EnvironmentSelection.Load(root, allowSample: true);
        return output.WriteLineAsync($"{options.App.Name} ({options.App.Environment}) [{options.FileName}]".AsMemory(), cancellationToken);
    }
}

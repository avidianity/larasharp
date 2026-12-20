using Larasharp.App.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console.Commands.Configuration;

internal sealed class AboutCommand(string root) : RuntimeCommand("about")
{
    public override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = File.Exists(Path.Combine(root, ".env"))
            ? EnvironmentFile.Load(root)
            : ApplicationOptions.LoadLocalDefaults(root);
        return output.WriteLineAsync($"{options.App.Name} ({options.App.Environment})".AsMemory(), cancellationToken);
    }
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Database;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

internal sealed class MakeMigrationCommand(string root) : RuntimeCommand("make:migration {name} {--down}")
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        string[] args = arguments.Has("down")
            ? ["make:migration", arguments.Get("name")!, "--down"]
            : ["make:migration", arguments.Get("name")!];
        var file = await MigrationCommand.RunAsync(args, "", null,
            Path.Combine(root, "database"), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(file.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

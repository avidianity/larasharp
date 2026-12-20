using Larasharp.Framework.Console;
using Larasharp.Framework.Database;

namespace Larasharp.App.Console.Commands.Database;

internal sealed class MakeMigrationCommand(string root) : RuntimeCommand("make:migration {name}")
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var file = await MigrationCommand.RunAsync(["make:migration", arguments.Get("name")!], "", null,
            Path.Combine(root, "database"), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(file.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

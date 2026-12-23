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
        string file;
        try
        {
            file = await MigrationCommand.RunAsync(args, "", null,
                Path.Combine(root, "database"), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (DatabaseCommand.Describe(error) is { } reason)
        {
            throw new RuntimeCommandException(reason, error);
        }
        await output.WriteLineAsync(file.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

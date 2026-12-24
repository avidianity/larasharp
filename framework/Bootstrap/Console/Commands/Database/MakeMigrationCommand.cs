using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Migrations;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

internal sealed class MakeMigrationCommand(string root) : RuntimeCommand("make:migration {name} {--down}")
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        string file;
        try
        {
            var driver = ResolveDriver();
            SqlFileCatalog.ValidateSegment(driver, "Expected a database driver name.", nameof(driver));
            file = MigrationFile.Create(
                Path.Combine(root, "database", "migrations", driver),
                arguments.Get("name")!,
                includeDown: arguments.Has("down"));
        }
        catch (Exception error) when (DatabaseCommand.Describe(error) is { } reason)
        {
            throw new RuntimeCommandException(reason, error);
        }
        await output.WriteLineAsync(file.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private string ResolveDriver()
    {
        try
        {
            return Definition.LoadConfiguration(root, allowSample: true).Database.Driver;
        }
        catch (FileNotFoundException)
        {
            return "pgsql";
        }
    }
}

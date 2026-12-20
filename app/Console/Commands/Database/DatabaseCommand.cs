using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.App.Console.Commands.Database;

internal abstract class DatabaseCommand(string root, string signature) : RuntimeCommand(signature)
{
    public sealed override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = EnvironmentFile.Load(root);
        var migrationOptions = MigrationOptions.Default with
        {
            RequireHistoryTriggers = options.Database.RequireHistoryTriggers,
        };
        var result = await MigrationCommand.RunAsync([Signature], DatabaseServiceProvider.ConnectionString(options),
            options.App.Environment, Path.Combine(root, "database"), migrationOptions, cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(result.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

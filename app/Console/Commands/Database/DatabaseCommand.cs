using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;

namespace Larasharp.App.Console.Commands.Database;

internal abstract class DatabaseCommand(string root, string signature) : RuntimeCommand(signature)
{
    public sealed override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = EnvironmentFile.Load(root);
        var result = await MigrationCommand.RunAsync([Signature], DatabaseServiceProvider.ConnectionString(options),
            options.App.Environment, Path.Combine(root, "database"), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(result.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

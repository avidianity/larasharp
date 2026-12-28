using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;

namespace Larasharp.Framework.Database.Commands;

/// <summary>Needs only the name of the driver and opens no connection, so it also runs before the database exists.</summary>
[CommandSignature("migrations:publish", "Add the migrations of the installed packages.", Boots = false, SourceOnly = true)]
internal sealed class MigrationsPublishCommand(IServiceProvider services) : ICommand
{
    /// <summary>Publishes the registered migrations for the selected database.</summary>
    public async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        var database = services.GetRequiredService<DatabaseOptions>();
        var driver = database.ResolveDriverName(services) ?? "";
        services.CheckDriver<IDatabaseDriver>("DB_CONNECTION", driver);
        var published = await MigrationPublisher.PublishAsync(
            [.. services.GetServices<PackageSql>()],
            driver,
            database.ResolveRoot(services),
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            cancellationToken).ConfigureAwait(false);
        foreach (var migration in published)
            await output.WriteLineAsync(migration.Summary.AsMemory(), cancellationToken).ConfigureAwait(false);
        // The other migrations can need a table of the central database, whatever the order of the packages is.
        var next = published.Where(static migration => migration.IsNew)
            .OrderByDescending(static migration => migration.Folder.StartsWith(PackageSql.CentralFolder + "/", StringComparison.Ordinal))
            .Select(static migration => migration.NextStep)
            .Distinct(StringComparer.Ordinal).DefaultIfEmpty("There is nothing to publish.");
        foreach (var sentence in next)
            await output.WriteLineAsync(sentence.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

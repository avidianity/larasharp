using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;

namespace Larasharp.Framework.Database.Commands;

/// <summary>Needs only the name of the driver, so it also runs before the application has a password for its database.</summary>
[CommandSignature("migrations:publish", "Add the migrations of the installed packages.", Boots = false, SourceOnly = true)]
internal sealed class MigrationsPublishCommand(IServiceProvider services) : ICommand
{
    public async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var driver = services.GetRequiredService<ApplicationOptions>().Database.Driver;
        services.CheckDriver<IDatabaseDriver>("DB_CONNECTION", driver);
        var published = await MigrationPublisher.PublishAsync(
            [.. services.GetServices<PackageSql>()],
            driver,
            services.GetRequiredService<IHostEnvironment>().ContentRootPath,
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            cancellationToken).ConfigureAwait(false);
        foreach (var migration in published)
            await output.WriteLineAsync(migration.Summary.AsMemory(), cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync((published.Any(static migration => migration.IsNew)
            ? "Next, run 'migrate'."
            : "There is nothing to publish.").AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}

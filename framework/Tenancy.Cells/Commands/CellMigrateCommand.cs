using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Cells;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("cell:migrate", "Apply the central migrations, unless a newer version of the application already did.")]
internal sealed class CellMigrateCommand(ApplicationOptions options, DatabaseOptions database, IServiceProvider services, IHostEnvironment environment, IDatabaseManager manager) : TenantCommand(manager)
{
    private readonly IDatabaseManager manager = manager;

    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        CellMigrations.RequirePostgres(database, services);
        context.Output.Line(await MigrationCommand.RunAsync(
            ["migrate"],
            manager,
            options.App.Environment,
            CellMigrations.CentralFolder(environment.ContentRootPath),
            MigrationOptions.Default with { RequireHistoryTriggers = database.RequireHistoryTriggers, AcceptsNewerDatabase = true },
            cancellationToken: context.CancellationToken).ConfigureAwait(false));
        return CommandExitCodes.Success;
    }
}

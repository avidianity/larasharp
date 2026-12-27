using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("cell:install", "Add the migrations that let this application run in cells.")]
internal sealed class CellInstallCommand(ApplicationOptions options, IHostEnvironment environment, IDatabaseManager manager, PackageSqlFiles files)
    : TenantCommand(manager)
{
    private const string Central = $"database/migrations/{CellsSql.Driver}";

    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        CellMigrations.RequirePostgres(options);
        var root = environment.ContentRootPath;
        if (MigrationPublisher.Find(Path.Combine(root, Central), TenantInstallCommand.MigrationName) is null)
            throw new TenancyException("The migration of the tenants is missing. Run 'tenant:install' first.");
        foreach (var migration in await files.PublishAsync(root, context.CancellationToken, CellsSql.Files.Package, CellsSql.TenantFiles.Package).ConfigureAwait(false))
            context.Output.Info(migration.Summary);
        context.Output.Line("Next, run 'migrate', and then 'tenant:migrate'.");
        return CommandExitCodes.Success;
    }
}

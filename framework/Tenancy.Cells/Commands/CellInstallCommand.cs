using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("cell:install", "Add the migrations that let this application run in cells.")]
internal sealed class CellInstallCommand(ApplicationOptions options, IHostEnvironment environment, IDatabaseManager manager, TimeProvider time)
    : TenantCommand(manager)
{
    private const string Central = $"database/migrations/{CellsSql.Driver}";
    private const string Tenant = $"database/tenant/migrations/{CellsSql.Driver}";

    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        CellMigrations.RequirePostgres(options);
        var root = environment.ContentRootPath;
        if (MigrationPublisher.Find(Path.Combine(root, Central), TenantInstallCommand.MigrationName) is null)
            throw new TenancyException("The migration of the tenants is missing. Run 'tenant:install' first.");
        await PublishAsync(Central, "create_cell_tables").ConfigureAwait(false);
        await PublishAsync(Tenant, "create_revoked_tokens").ConfigureAwait(false);
        context.Output.Line("Next, run 'migrate', and then 'tenant:migrate'.");
        return CommandExitCodes.Success;

        Task PublishAsync(string folder, string name) =>
            MigrationPublisher.PublishAsync(context, root, folder, name, CellsSql.Text(name), time.GetUtcNow());
    }
}

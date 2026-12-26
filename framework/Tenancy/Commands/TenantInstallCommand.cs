using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:install", "Add the tenancy migration and the folders for tenant SQL files.", Boots = false)]
internal sealed class TenantInstallCommand(IHostEnvironment environment, IDatabaseManager manager, TimeProvider time) : TenantCommand(manager)
{
    internal const string MigrationName = "create_tenancy_tables";
    private const string HistoryMigration = "*_history.sql";
    private readonly IDatabaseManager manager = manager;

    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var driver = SqlFileCatalog.NormalizeDriver(manager.CentralConnection().Driver.Name, nameof(manager));
        var central = Directory.CreateDirectory(PathOf("migrations", driver)).FullName;
        var tenant = Directory.CreateDirectory(PathOf("tenant", "migrations", driver)).FullName;
        Directory.CreateDirectory(PathOf("tenant", "queries", driver));
        Directory.CreateDirectory(PathOf("tenant", "seeders"));
        await MigrationPublisher.PublishAsync(
            context, environment.ContentRootPath, $"database/migrations/{driver}", MigrationName,
            TenantSql.Text(driver, MigrationName), time.GetUtcNow()).ConfigureAwait(false);
        CopyHistoryMigration(context, central, tenant);
        context.Output.Line("Next, run 'migrate', and then 'tenant:create'.");
        return CommandExitCodes.Success;
    }

    /// <summary>Gives tenant databases the change history that the starter application has in its central database.</summary>
    private static void CopyHistoryMigration(ConsoleContext context, string central, string tenant)
    {
        if (Directory.EnumerateFiles(central, HistoryMigration).FirstOrDefault() is not { } source
            || Directory.EnumerateFiles(tenant, HistoryMigration).Any())
            return;
        File.Copy(source, Path.Combine(tenant, Path.GetFileName(source)));
        context.Output.Info($"Copied {Path.GetFileName(source)} to the tenant migrations.");
    }

    private string PathOf(params string[] parts) => Path.Combine([environment.ContentRootPath, "database", .. parts]);
}

using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:install", "Add the tenancy migration and the folders for tenant SQL files.")]
internal sealed class TenantInstallCommand(IHostEnvironment environment, IDatabaseManager manager, TimeProvider time) : TenantCommand(manager)
{
    private const string MigrationName = "create_tenancy_tables";
    private const string HistoryMigration = "*_history.sql";
    private readonly IDatabaseManager manager = manager;

    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var driver = SqlFileCatalog.NormalizeDriver(manager.CentralConnection().Driver.Name, nameof(manager));
        var central = Directory.CreateDirectory(PathOf("migrations", driver)).FullName;
        var tenant = Directory.CreateDirectory(PathOf("tenant", "migrations", driver)).FullName;
        Directory.CreateDirectory(PathOf("tenant", "queries", driver));
        Directory.CreateDirectory(PathOf("tenant", "seeders"));
        await PublishMigrationAsync(context, central, driver).ConfigureAwait(false);
        CopyHistoryMigration(context, central, tenant);
        context.Output.Line("Next, run 'migrate', and then 'tenant:create'.");
        return CommandExitCodes.Success;
    }

    private async Task PublishMigrationAsync(ConsoleContext context, string folder, string driver)
    {
        if (Directory.EnumerateFiles(folder, $"*_{MigrationName}.sql").FirstOrDefault() is { } existing)
        {
            context.Output.Info($"The migration already exists: {Path.GetFileName(existing)}");
            return;
        }

        var file = $"{time.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}_{MigrationName}.sql";
        await File.WriteAllTextAsync(Path.Combine(folder, file), TenantSql.Text(driver, MigrationName), context.CancellationToken).ConfigureAwait(false);
        context.Output.Info($"Created database/migrations/{driver}/{file}");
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

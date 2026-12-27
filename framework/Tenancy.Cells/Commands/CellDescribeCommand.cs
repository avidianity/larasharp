using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Commands;

/// <summary>Prints what the tools of a deployment must know about this version. Logs go to standard error, so the output is only JSON.</summary>
[CommandSignature("cell:describe", "Print the version, key fingerprints, job names, and migrations of this application as JSON.")]
internal sealed class CellDescribeCommand(ApplicationOptions options, DatabaseOptions database, IServiceProvider services, IHostEnvironment environment, IDatabaseManager manager, JobRegistry jobs, CellProcess process,
    JwtOptions? jwt = null, CellSettings? cell = null)
    : TenantCommand(manager), IStandardStreamCommand
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        CellMigrations.RequirePostgres(database, services);
        var central = CellMigrations.Central(environment.ContentRootPath);
        if (central.Count == 0)
        {
            throw new TenancyException(
                $"The folder '{CellMigrations.CentralFolder(environment.ContentRootPath)}' has no migrations. Run cell:describe in the folder of the application, where the folder 'database' is.");
        }
        var json = CellDescription.Write(
            process.Version,
            KeyFingerprints.Of(options, jwt, cell),
            jobs.Types.Select(JobRegistry.NameOf).Order(StringComparer.Ordinal),
            central,
            CellMigrations.Tenant(environment.ContentRootPath));
        await context.Output.Writer.WriteLineAsync(json.AsMemory(), context.CancellationToken).ConfigureAwait(false);
        return CommandExitCodes.Success;
    }
}

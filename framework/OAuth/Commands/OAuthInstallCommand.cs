using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:install", "Add the OAuth migration and create a signing key.", Boots = false)]
internal sealed class OAuthInstallCommand(
    IHostEnvironment environment, PackageSqlFiles files, IScopedApplication? application = null) : ConsoleCommand
{
    internal const string MigrationName = "create_oauth_tables";
    internal const string CentralFolder = "database/migrations";

    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var migration in await files.PublishAsync(environment.ContentRootPath, context.CancellationToken, OAuthSql.Package).ConfigureAwait(false))
            context.Output.Info(migration.Summary);
        var keys = new SigningKeyFile(environment.ContentRootPath);
        if (!keys.Exists)
            context.Output.Warn("There is no .env file. Run 'oauth:keys --show' and store the values in your secret manager.");
        else
        {
            try
            {
                context.Output.Info(await keys.CreateAsync(context.CancellationToken).ConfigureAwait(false)
                    ? "OAuth signing key written to .env." : "The signing key already exists.");
            }
            catch (InvalidOperationException error)
            {
                context.Output.Error(error.Message);
                return CommandExitCodes.Failure;
            }
        }
        context.Output.Line($"Next, run '{application?.MigrateCommand ?? "migrate"}'.");
        return CommandExitCodes.Success;
    }
}

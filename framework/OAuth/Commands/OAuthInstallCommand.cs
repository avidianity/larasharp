using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:install", "Add the OAuth migration and create a signing key.", Boots = false)]
internal sealed class OAuthInstallCommand(
    IHostEnvironment environment, IDatabaseManager databases, TimeProvider time, IScopedApplication? application = null) : ConsoleCommand
{
    internal const string MigrationName = "create_oauth_tables";
    internal const string CentralFolder = "database/migrations";

    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await PublishMigrationAsync(context).ConfigureAwait(false);
        var keys = new SigningKeyFile(environment.ContentRootPath);
        if (!keys.Exists)
            context.Output.Warn("There is no .env file. Run 'oauth:keys --show' and store the values in your secret manager.");
        else if (await keys.CreateAsync(context.CancellationToken).ConfigureAwait(false))
            context.Output.Info("OAuth signing key written to .env.");
        else
            context.Output.Info("The signing key already exists.");
        context.Output.Line($"Next, run '{application?.MigrateCommand ?? "migrate"}'.");
        return CommandExitCodes.Success;
    }

    private async Task PublishMigrationAsync(ConsoleContext context)
    {
        var driver = SqlFileCatalog.NormalizeDriver(databases.CentralConnection().Driver.Name, nameof(databases));
        var relative = $"{application?.MigrationFolder ?? CentralFolder}/{driver}";
        var folder = Path.Combine(environment.ContentRootPath, relative);
        Directory.CreateDirectory(folder);
        if (Directory.EnumerateFiles(folder, $"*_{MigrationName}.sql").FirstOrDefault() is { } existing)
        {
            context.Output.Info($"The migration already exists: {Path.GetFileName(existing)}");
            return;
        }

        var stamp = time.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var file = $"{stamp}_{MigrationName}.sql";
        var text = OAuthSql.Text(driver, MigrationName);
        await File.WriteAllTextAsync(Path.Combine(folder, file), text, context.CancellationToken).ConfigureAwait(false);
        context.Output.Info($"Created {relative}/{file}");
    }
}

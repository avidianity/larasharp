using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Globalization;

namespace Larasharp.Framework.OAuth.Commands;

[CommandSignature("oauth:install", "Add the OAuth migration and create a signing key.")]
internal sealed class OAuthInstallCommand(IHostEnvironment environment, IDatabaseConnection connection, TimeProvider time) : ConsoleCommand
{
    private const string MigrationName = "create_oauth_tables";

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
        context.Output.Line("Next, run 'migrate'.");
        return CommandExitCodes.Success;
    }

    private async Task PublishMigrationAsync(ConsoleContext context)
    {
        var driver = SqlFileCatalog.NormalizeDriver(connection.Driver.Name, nameof(connection));
        var folder = Path.Combine(environment.ContentRootPath, "database", "migrations", driver);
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
        context.Output.Info($"Created database/migrations/{driver}/{file}");
    }
}

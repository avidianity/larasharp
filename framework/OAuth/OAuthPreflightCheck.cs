using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.OAuth.Commands;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth;

/// <summary>Stops an HTTP server that has no usable signing key. Console commands still run, so they can create one.</summary>
internal sealed class OAuthPreflightCheck(IHostEnvironment environment, IScopedApplication? application = null) : IPreflightCheck
{
    public Task CheckAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _ = services.GetRequiredService<SigningKeys>();
        if (application is not null && HasMigration(OAuthInstallCommand.CentralFolder) && !HasMigration(application.MigrationFolder))
        {
            throw new InvalidOperationException(
                $"The OAuth tables are only in the central database, but every tenant needs them. Run 'oauth:install', and then '{application.MigrateCommand}'.");
        }

        return Task.CompletedTask;
    }

    private bool HasMigration(string folder)
    {
        var path = Path.Combine(environment.ContentRootPath, folder);
        return Directory.Exists(path)
            && Directory.EnumerateFiles(path, $"*_{OAuthInstallCommand.MigrationName}.sql", SearchOption.AllDirectories).Any();
    }
}

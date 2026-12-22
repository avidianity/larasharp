using Larasharp.Framework.Database.Contracts;

namespace Larasharp.App.Database.Seeders;

internal sealed class DatabaseSeeder : ISeeder
{
    public Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}

using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Adds one row on every run, so a second run is visible.</summary>
internal sealed class DatabaseSeeder : ITenantSeeder
{
    public async Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        if (ServiceScope.Services.Provider.GetService<SeederAction>() is { } action)
            await action.RunAsync().ConfigureAwait(false);
        var id = Guid.CreateVersion7().ToString();
        await connection.ExecuteAsync($"insert into items (id, name) values ({id}, {"seeded"})", cancellationToken).ConfigureAwait(false);
    }
}

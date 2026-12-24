using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Adds one row on every run, so a second run is visible.</summary>
internal sealed class DatabaseSeeder : ITenantSeeder
{
    public Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        var id = Guid.CreateVersion7().ToString();
        return connection.ExecuteAsync($"insert into items (id, name) values ({id}, {"seeded"})", cancellationToken);
    }
}

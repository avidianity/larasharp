using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Holds the tenant seeders of the application by class name.</summary>
internal sealed class TenantSeeders(ApplicationAssembly application)
{
    internal IReadOnlyDictionary<string, ISeeder> All { get; } = Discovery.Create<ITenantSeeder>(application.Value)
        .ToDictionary(static seeder => seeder.GetType().Name, static ISeeder (seeder) => new Adapter(seeder), StringComparer.Ordinal);

    private sealed class Adapter(ITenantSeeder seeder) : ISeeder
    {
        public Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) =>
            seeder.SeedAsync(connection, cancellationToken);
    }
}

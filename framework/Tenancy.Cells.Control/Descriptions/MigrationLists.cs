namespace Larasharp.Framework.Tenancy.Descriptions;

/// <summary>The migrations of one version, in the order in which they run.</summary>
/// <param name="Central">The migrations of the central database.</param>
/// <param name="Tenant">The migrations of each tenant database.</param>
internal sealed record MigrationLists(IReadOnlyList<DescribedMigration> Central, IReadOnlyList<DescribedMigration> Tenant);

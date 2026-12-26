using Larasharp.Framework.Tenancy.Descriptions;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>The version that runs while the pending migrations run, and whose processes may use everything that its own migrations create.</summary>
/// <param name="Migrations">Its migrations for the same kind of database as the checked one, or null when no version runs. An empty list is not known, so it stops the check.</param>
internal sealed record RunningVersion(IReadOnlyList<DescribedMigration>? Migrations)
{
    /// <summary>No process of any version runs, for example before the first cell starts. The check cannot verify this, so the caller must.</summary>
    internal static RunningVersion None { get; } = new(Migrations: null);
}

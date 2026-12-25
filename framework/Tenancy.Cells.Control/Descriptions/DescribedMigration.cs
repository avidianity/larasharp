namespace Larasharp.Framework.Tenancy.Descriptions;

/// <summary>One migration of a version.</summary>
/// <param name="Name">The name of its file.</param>
/// <param name="Checksum">The checksum that the migration runner stores.</param>
/// <param name="Sql">The SQL that it runs, or null when the description comes from the central database.</param>
internal sealed record DescribedMigration(string Name, string Checksum, string? Sql = null);

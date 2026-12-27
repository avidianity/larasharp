namespace Larasharp.Framework.Database;

/// <summary>A migration of a package in the folder of the application.</summary>
/// <param name="Folder">The folder, relative to the application.</param>
/// <param name="File">The name of the file, with the time that orders it.</param>
/// <param name="IsNew">False when the application had the migration before.</param>
/// <param name="NextStep">The sentence that names the commands to run after a new migration.</param>
public sealed record PublishedMigration(string Folder, string File, bool IsNew, string NextStep)
{
    /// <summary>Gets the sentence that a command prints.</summary>
    public string Summary => IsNew ? $"Created {Folder}/{File}" : $"The migration already exists: {File}";
}

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Options controlling migration and seeding execution.</summary>
public sealed record MigrationOptions(
    bool Pretend = false,
    int? Step = null,
    bool RequireHistoryTriggers = true,
    bool Force = false,
    bool IncludeDown = false,
    string? SeederClass = null,
    bool Seed = false,
    bool ProhibitDestructive = false)
{
    public static MigrationOptions Default { get; } = new();

    /// <summary>
    /// Gets a value indicating whether 'migrate' accepts a database that a newer version of the application has migrated.
    /// The files of this version must still be the first migrations of the database, and then there is nothing to do.
    /// </summary>
    internal bool AcceptsNewerDatabase { get; init; }

    internal void Validate()
    {
        if (Step is <= 0)
            throw MigrationFailure.MarkSafe(new ArgumentOutOfRangeException(nameof(Step), "Step must be a positive integer."));
    }
}

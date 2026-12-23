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

    internal void Validate()
    {
        if (Step is <= 0)
            throw MigrationFailure.MarkSafe(new ArgumentOutOfRangeException(nameof(Step), "Step must be a positive integer."));
    }
}

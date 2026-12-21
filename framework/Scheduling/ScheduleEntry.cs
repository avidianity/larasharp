namespace Larasharp.Framework.Scheduling;

/// <summary>A row of <c>schedule:list</c>.</summary>
/// <param name="Expression">The cron expression (including sub-minute interval when configured).</param>
/// <param name="Name">The scheduled job name.</param>
/// <param name="Next">The next due time.</param>
public sealed record ScheduleEntry(string Expression, string Name, DateTimeOffset? Next)
{
    /// <summary>Gets the optional human-readable description.</summary>
    public string? Description { get; init; }
}

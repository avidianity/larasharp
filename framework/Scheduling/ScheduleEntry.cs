namespace Larasharp.Framework.Scheduling;

/// <summary>A row of <c>schedule:list</c>.</summary>
/// <param name="Expression">The cron expression (including sub-minute interval when configured).</param>
/// <param name="Name">The scheduled job name.</param>
/// <param name="Next">The next due time.</param>
public sealed record ScheduleEntry(string Expression, string Name, DateTimeOffset? Next)
{
    /// <summary>Gets the optional human-readable description.</summary>
    public string? Description { get; init; }

    /// <summary>Gets what the task repeats for, such as <c>each tenant</c>, or null for a task that runs once.</summary>
    public string? RunsFor { get; init; }

    internal static ScheduleEntry Of(ScheduledJob job, DateTimeOffset? next, TimeZoneInfo? displayTimeZone, string? runsFor) =>
        new(job.DisplayExpression, job.Name, next is { } due && displayTimeZone is not null ? TimeZoneInfo.ConvertTime(due, displayTimeZone) : next)
        {
            Description = job.TaskDescription,
            RunsFor = runsFor,
        };
}

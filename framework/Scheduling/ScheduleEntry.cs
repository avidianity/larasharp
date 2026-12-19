namespace Larasharp.Framework.Scheduling;

/// <summary>A row of <c>schedule:list</c>.</summary>
/// <param name="Expression">The cron expression.</param>
/// <param name="Name">The scheduled job name.</param>
/// <param name="Next">The next due minute in UTC.</param>
public sealed record ScheduleEntry(string Expression, string Name, DateTimeOffset? Next);

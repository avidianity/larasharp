namespace Larasharp.Framework.Scheduling.Events;

/// <summary>Raised immediately before a due scheduled task executes or dispatches.</summary>
/// <param name="Name">The scheduled task name.</param>
/// <param name="Expression">The cron expression text.</param>
/// <param name="ScheduledAt">The UTC timestamp of the scheduled tick.</param>
public sealed record ScheduledTaskStartingEvent(string Name, string Expression, DateTimeOffset ScheduledAt);

namespace Larasharp.Framework.Scheduling.Events;

/// <summary>Raised when a due scheduled task is skipped by a filter or lock.</summary>
/// <param name="Name">The scheduled task name.</param>
/// <param name="Expression">The cron expression text.</param>
/// <param name="ScheduledAt">The UTC timestamp of the scheduled tick.</param>
/// <param name="Reason">Why the task was skipped.</param>
public sealed record ScheduledTaskSkippedEvent(string Name, string Expression, DateTimeOffset ScheduledAt, string Reason);

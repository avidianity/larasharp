namespace Larasharp.Framework.Scheduling.Events;

/// <summary>Raised after a due scheduled task finishes executing or dispatching.</summary>
/// <param name="Name">The scheduled task name.</param>
/// <param name="Expression">The cron expression text.</param>
/// <param name="ScheduledAt">The UTC timestamp of the scheduled tick.</param>
/// <param name="Runtime">The elapsed execution duration.</param>
public sealed record ScheduledTaskFinishedEvent(string Name, string Expression, DateTimeOffset ScheduledAt, TimeSpan Runtime);

namespace Larasharp.Framework.Scheduling.Events;

/// <summary>Raised when a due scheduled task throws during execution or dispatch.</summary>
/// <param name="Name">The scheduled task name.</param>
/// <param name="Expression">The cron expression text.</param>
/// <param name="ScheduledAt">The UTC timestamp of the scheduled tick.</param>
/// <param name="Runtime">The elapsed duration before failure.</param>
/// <param name="Exception">The unhandled exception.</param>
public sealed record ScheduledTaskFailedEvent(string Name, string Expression, DateTimeOffset ScheduledAt, TimeSpan Runtime, Exception Exception);

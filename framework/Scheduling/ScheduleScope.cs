namespace Larasharp.Framework.Scheduling;

/// <summary>An isolation scope that scheduled tasks can run in.</summary>
/// <param name="Key">The value of the isolation scope.</param>
/// <param name="Name">The name for people, in output and logs.</param>
/// <param name="TimeZone">The time zone of tasks that do not set one.</param>
/// <param name="IsActive">Whether the scope runs work now.</param>
internal sealed record ScheduleScope(string Key, string Name, string TimeZone, bool IsActive);

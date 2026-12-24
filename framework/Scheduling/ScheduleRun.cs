namespace Larasharp.Framework.Scheduling;

/// <summary>What one scheduler pass did with a due job.</summary>
/// <param name="Name">The scheduled job name.</param>
/// <param name="Minute">The due minute in UTC.</param>
/// <param name="Dispatched">Whether the job was pushed.</param>
/// <param name="Reason">Why it was skipped, or empty.</param>
public sealed record ScheduleRun(string Name, DateTimeOffset Minute, bool Dispatched, string Reason)
{
    /// <summary>Gets the name of the isolation scope, such as the tenant code, for a task that runs in each scope.</summary>
    public string? Scope { get; init; }
}

using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Scheduling;

/// <summary>The one list of timed jobs, like Laravel's schedule. All times are UTC.</summary>
public sealed class Schedule
{
    private readonly List<ScheduledJob> jobs = [];

    /// <summary>Gets the scheduled jobs in registration order.</summary>
    public IReadOnlyList<ScheduledJob> Jobs => jobs;

    /// <summary>Schedules a job instance, pushed onto the queue whenever due.</summary>
    /// <param name="job">The job.</param>
    /// <param name="options">Where to dispatch it.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Job(Job job, DispatchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        var entry = new ScheduledJob(job, options ?? new DispatchOptions());
        jobs.Add(entry);
        return entry;
    }

    /// <summary>Schedules a job created with its parameterless constructor.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Job<T>()
        where T : Job, new() => Job(new T());
}

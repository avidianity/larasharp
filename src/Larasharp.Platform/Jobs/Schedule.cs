using System.Globalization;

namespace Larasharp.Platform.Jobs;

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
    public ScheduledJob Job(Job job, Dispatch? options = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        var entry = new ScheduledJob(job, options ?? new Dispatch());
        jobs.Add(entry);
        return entry;
    }

    /// <summary>Schedules a job created with its parameterless constructor.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Job<T>()
        where T : Job, new() => Job(new T());
}

/// <summary>One scheduled job with its frequency and constraints.</summary>
public sealed class ScheduledJob
{
    internal ScheduledJob(Job job, Dispatch options)
    {
        Job = job;
        Options = options;
        Name = JobRegistry.NameOf(job.GetType());
    }

    /// <summary>Gets the cron expression; the default runs every minute.</summary>
    public CronExpression Expression { get; private set; } = CronExpression.Parse("* * * * *");

    /// <summary>Gets the name used for locks and listings.</summary>
    public string Name { get; private set; }

    /// <summary>Gets the lock lifetime when overlap prevention is on, or null when off.</summary>
    public TimeSpan? OverlapExpiry { get; private set; }

    /// <summary>Gets a value indicating whether only one scheduler may dispatch each due minute.</summary>
    public bool OneServer { get; private set; }

    internal Job Job { get; }

    internal Dispatch Options { get; }

    /// <summary>Sets a cron expression.</summary>
    /// <param name="expression">The five-field expression.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob Cron(string expression)
    {
        Expression = CronExpression.Parse(expression);
        return this;
    }

    /// <summary>Runs every minute.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob EveryMinute() => Cron("* * * * *");

    /// <summary>Runs every five minutes.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob EveryFiveMinutes() => Cron("*/5 * * * *");

    /// <summary>Runs every fifteen minutes.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob EveryFifteenMinutes() => Cron("*/15 * * * *");

    /// <summary>Runs at the start of every hour.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob Hourly() => Cron("0 * * * *");

    /// <summary>Runs every hour at a minute.</summary>
    /// <param name="minute">The minute, 0 to 59.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob HourlyAt(int minute) => Cron(string.Create(CultureInfo.InvariantCulture, $"{minute} * * * *"));

    /// <summary>Runs at midnight UTC.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob Daily() => Cron("0 0 * * *");

    /// <summary>Runs daily at a UTC time.</summary>
    /// <param name="time">The time as <c>HH:mm</c>.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob DailyAt(string time)
    {
        var parsed = TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture);
        return Cron(string.Create(CultureInfo.InvariantCulture, $"{parsed.Minute} {parsed.Hour} * * *"));
    }

    /// <summary>Runs at midnight UTC on Sunday.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob Weekly() => Cron("0 0 * * 0");

    /// <summary>Runs at midnight UTC on the first day of each month.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob Monthly() => Cron("0 0 1 * *");

    /// <summary>Sets the name used for locks and listings.</summary>
    /// <param name="name">The name.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob Named(string name)
    {
        Name = name;
        return this;
    }

    /// <summary>Skips a due run while the previous run's job has not finished or failed.</summary>
    /// <param name="expiresAfter">How long the lock lasts if a worker dies; the default is 24 hours.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob WithoutOverlapping(TimeSpan? expiresAfter = null)
    {
        OverlapExpiry = expiresAfter ?? TimeSpan.FromHours(24);
        return this;
    }

    /// <summary>Lets only one of several racing schedulers dispatch each due minute.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob OnOneServer()
    {
        OneServer = true;
        return this;
    }
}

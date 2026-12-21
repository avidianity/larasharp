using Larasharp.Framework.Queue;
using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>One scheduled job, callback, or command with its frequency and constraints.</summary>
public sealed class ScheduledJob
{
    private static readonly string[] DailyAtFormats = ["HH:mm", "H:mm"];
    private readonly List<Func<IServiceProvider?, CancellationToken, Task<bool>>> filters = [];

    internal ScheduledJob(Job job, DispatchOptions options)
    {
        Job = job;
        Options = options;
        Name = JobRegistry.NameOf(job.GetType());
    }

    internal ScheduledJob(string name, Func<IServiceProvider?, CancellationToken, Task> callback)
    {
        Name = name;
        Callback = callback;
        Options = new DispatchOptions();
    }

    /// <summary>Gets the cron expression; the default runs every minute.</summary>
    public CronExpression Expression { get; private set; } = CronExpression.Parse("* * * * *");

    /// <summary>Gets the name used for locks and listings.</summary>
    public string Name { get; private set; }

    /// <summary>Gets the time zone in which <see cref="Expression"/> is evaluated. Defaults to UTC.</summary>
    public TimeZoneInfo Zone { get; private set; } = TimeZoneInfo.Utc;

    /// <summary>Gets the lock lifetime when overlap prevention is on, or null when off.</summary>
    public TimeSpan? OverlapExpiry { get; private set; }

    /// <summary>Gets a value indicating whether only one scheduler may dispatch each due minute.</summary>
    public bool OneServer { get; private set; }

    internal Job? Job { get; }

    internal Func<IServiceProvider?, CancellationToken, Task>? Callback { get; }

    internal DispatchOptions Options { get; }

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

    /// <summary>Runs at midnight in the entry's time zone.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob Daily() => Cron("0 0 * * *");

    /// <summary>Runs daily at a time in the entry's time zone.</summary>
    /// <param name="time">The time as <c>HH:mm</c> or <c>H:mm</c>.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob DailyAt(string time)
    {
        var parsed = TimeOnly.ParseExact(time, DailyAtFormats, CultureInfo.InvariantCulture);
        return Cron(string.Create(CultureInfo.InvariantCulture, $"{parsed.Minute} {parsed.Hour} * * *"));
    }

    /// <summary>Runs at midnight on Sunday in the entry's time zone.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob Weekly() => Cron("0 0 * * 0");

    /// <summary>Runs at midnight on the first day of each month in the entry's time zone.</summary>
    /// <returns>This entry.</returns>
    public ScheduledJob Monthly() => Cron("0 0 1 * *");

    /// <summary>Evaluates the schedule in the given IANA or system time zone.</summary>
    /// <param name="timeZoneId">The time zone identifier, such as <c>America/New_York</c>.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob Timezone(string timeZoneId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZoneId);
        return Timezone(TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
    }

    /// <summary>Evaluates the schedule in the given time zone.</summary>
    /// <param name="timeZone">The time zone.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob Timezone(TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        Zone = timeZone;
        return this;
    }

    /// <summary>Runs the entry only when <paramref name="predicate"/> returns true.</summary>
    /// <param name="predicate">The guard predicate.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob When(Func<bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return When((_, _) => Task.FromResult(predicate()));
    }

    /// <summary>Runs the entry only when <paramref name="predicate"/> returns true.</summary>
    /// <param name="predicate">The async guard predicate.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob When(Func<IServiceProvider?, CancellationToken, Task<bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        filters.Add(predicate);
        return this;
    }

    /// <summary>Skips the entry when <paramref name="predicate"/> returns true.</summary>
    /// <param name="predicate">The skip predicate.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob Skip(Func<bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Skip((_, _) => Task.FromResult(predicate()));
    }

    /// <summary>Skips the entry when <paramref name="predicate"/> returns true.</summary>
    /// <param name="predicate">The async skip predicate.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob Skip(Func<IServiceProvider?, CancellationToken, Task<bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        filters.Add(async (services, token) => !await predicate(services, token).ConfigureAwait(false));
        return this;
    }

    /// <summary>Sets the name used for locks and listings.</summary>
    /// <param name="name">The name.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob Named(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
        return this;
    }

    /// <summary>Skips a due run while the previous run's job has not finished or failed.</summary>
    /// <param name="expiresAfter">How long the lock lasts if a worker dies; the default is 24 hours.</param>
    /// <returns>This entry.</returns>
    public ScheduledJob WithoutOverlapping(TimeSpan? expiresAfter = null)
    {
        if (expiresAfter is { } expiry)
            ArgumentOutOfRangeException.ThrowIfLessThan(expiry, TimeSpan.FromMilliseconds(1), nameof(expiresAfter));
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

    internal async Task<bool> ShouldRunAsync(IServiceProvider? services, CancellationToken cancellationToken)
    {
        foreach (var filter in filters)
        {
            if (!await filter(services, cancellationToken).ConfigureAwait(false))
                return false;
        }
        return true;
    }
}

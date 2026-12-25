using Larasharp.Framework.Queue;
using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>One scheduled job, callback, or command with its frequency, constraints, and lifecycle hooks.</summary>
public sealed class ScheduledJob
{
    private static readonly string[] TimeFormats = ["HH:mm", "H:mm"];

    private readonly List<Func<IServiceProvider?, DateTimeOffset, CancellationToken, Task<bool>>> filters = [];
    private readonly List<Func<DateTimeOffset, bool>> windows = [];
    private readonly List<Func<IServiceProvider?, CancellationToken, Task>> beforeHooks = [];
    private readonly List<Func<IServiceProvider?, CancellationToken, Task>> afterHooks = [];
    private readonly List<Func<IServiceProvider?, CancellationToken, Task>> successHooks = [];
    private readonly List<Func<IServiceProvider?, Exception, CancellationToken, Task>> failureHooks = [];

    internal ScheduledJob(string name, Func<Job> jobFactory, DispatchOptions options)
    {
        Name = name;
        JobFactory = jobFactory;
        Options = options;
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

    /// <summary>Gets an optional human-readable description shown in listings.</summary>
    public string? TaskDescription { get; private set; }

    /// <summary>Gets the time zone in which <see cref="Expression"/> and time windows are evaluated. Defaults to UTC.</summary>
    public TimeZoneInfo Zone { get; private set; } = TimeZoneInfo.Utc;

    /// <summary>Gets a value indicating whether the task sets its time zone itself.</summary>
    internal bool HasOwnZone { get; private set; }

    /// <summary>Gets a value indicating whether the task runs once in each isolation scope.</summary>
    internal bool IsPerScope { get; private set; }

    /// <summary>Gets the place of the task in the schedule.</summary>
    internal int Position { get; set; }

    /// <summary>Gets the console command that the task runs, or null.</summary>
    internal string? CommandName { get; init; }

    /// <summary>Gets the lock lifetime when overlap prevention is on, or null when off.</summary>
    public TimeSpan? OverlapExpiry { get; private set; }

    /// <summary>Gets a value indicating whether only one scheduler may run each due tick.</summary>
    public bool OneServer { get; private set; }

    /// <summary>Gets a value indicating whether the entry runs even when the application is in maintenance mode.</summary>
    public bool RunsInMaintenanceMode { get; private set; }

    /// <summary>Gets the sub-minute interval in seconds when configured, or null for minute-granularity schedules.</summary>
    public int? RepeatSeconds { get; private set; }

    internal bool LastDayOfMonthOnly { get; private set; }

    internal Func<Job>? JobFactory { get; }

    internal Func<IServiceProvider?, CancellationToken, Task>? Callback { get; }

    internal DispatchOptions Options { get; }

    internal string DisplayExpression =>
        RepeatSeconds is { } seconds
            ? string.Create(CultureInfo.InvariantCulture, $"{Expression.Text} (every {seconds}s)")
            : Expression.Text;

    /// <summary>Sets a cron expression or standard <c>@</c> macro.</summary>
    public ScheduledJob Cron(string expression)
    {
        Expression = CronExpression.Parse(expression);
        RepeatSeconds = null;
        LastDayOfMonthOnly = false;
        return this;
    }

    /// <summary>Runs every minute.</summary>
    public ScheduledJob EveryMinute() => Splice([(0, "*")], resetSubMinute: true, resetLastDay: true);

    /// <summary>Runs every five minutes.</summary>
    public ScheduledJob EveryFiveMinutes() => Splice([(0, "*/5")], resetSubMinute: true);

    /// <summary>Runs every fifteen minutes.</summary>
    public ScheduledJob EveryFifteenMinutes() => Splice([(0, "*/15")], resetSubMinute: true);

    /// <summary>Runs at the start of every hour.</summary>
    public ScheduledJob Hourly() => Splice([(0, "0")], resetSubMinute: true);

    /// <summary>Runs every hour at a specific minute (0 to 59).</summary>
    public ScheduledJob HourlyAt(int minute)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minute);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minute, 59);
        return Splice([(0, minute.ToString(CultureInfo.InvariantCulture))], resetSubMinute: true);
    }

    /// <summary>Runs at midnight in the entry's time zone.</summary>
    public ScheduledJob Daily() => Splice([(0, "0"), (1, "0")], resetSubMinute: true);

    /// <summary>Runs daily at a time (<c>HH:mm</c> or <c>H:mm</c>) in the entry's time zone.</summary>
    public ScheduledJob DailyAt(string time)
    {
        var parsed = ParseTime(time);
        return Splice(
            [(0, parsed.Minute.ToString(CultureInfo.InvariantCulture)), (1, parsed.Hour.ToString(CultureInfo.InvariantCulture))],
            resetSubMinute: true);
    }

    /// <summary>Runs at midnight on Sunday in the entry's time zone.</summary>
    public ScheduledJob Weekly() => Splice([(0, "0"), (1, "0"), (4, "0")], resetSubMinute: true);

    /// <summary>Runs at midnight on the first day of each month in the entry's time zone.</summary>
    public ScheduledJob Monthly() => Splice([(0, "0"), (1, "0"), (2, "1")], resetSubMinute: true, resetLastDay: true);

    /// <summary>Evaluates the schedule in the given IANA or system time zone.</summary>
    public ScheduledJob Timezone(string timeZoneId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZoneId);
        return Timezone(TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
    }

    /// <summary>Evaluates the schedule in the given time zone.</summary>
    public ScheduledJob Timezone(TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        Zone = timeZone;
        HasOwnZone = true;
        return this;
    }

    internal ScheduledJob InEachScope()
    {
        IsPerScope = true;
        return this;
    }

    /// <summary>Returns the same task on the clock of another time zone.</summary>
    internal ScheduledJob InZone(TimeZoneInfo timeZone)
    {
        var copy = (ScheduledJob)MemberwiseClone();
        copy.Zone = timeZone;
        return copy;
    }

    /// <summary>Runs the entry only when <paramref name="predicate"/> returns true.</summary>
    public ScheduledJob When(Func<bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return When((_, _) => Task.FromResult(predicate()));
    }

    /// <summary>Runs the entry only when <paramref name="predicate"/> returns true.</summary>
    public ScheduledJob When(Func<IServiceProvider?, CancellationToken, Task<bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        filters.Add((services, _, token) => predicate(services, token));
        return this;
    }

    /// <summary>Skips the entry when <paramref name="predicate"/> returns true.</summary>
    public ScheduledJob Skip(Func<bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Skip((_, _) => Task.FromResult(predicate()));
    }

    /// <summary>Skips the entry when <paramref name="predicate"/> returns true.</summary>
    public ScheduledJob Skip(Func<IServiceProvider?, CancellationToken, Task<bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        filters.Add(async (services, _, token) => !await predicate(services, token).ConfigureAwait(false));
        return this;
    }

    /// <summary>Sets the name used for locks and listings.</summary>
    public ScheduledJob Named(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
        return this;
    }

    /// <summary>Sets an optional human-readable description shown in <c>schedule:list</c>.</summary>
    public ScheduledJob Description(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        TaskDescription = description.Trim();
        return this;
    }

    /// <summary>Skips a due run while the previous run's job has not finished or failed.</summary>
    public ScheduledJob WithoutOverlapping(TimeSpan? expiresAfter = null)
    {
        if (expiresAfter is { } expiry)
            ArgumentOutOfRangeException.ThrowIfLessThan(expiry, TimeSpan.FromMilliseconds(1), nameof(expiresAfter));
        OverlapExpiry = expiresAfter ?? TimeSpan.FromHours(24);
        return this;
    }

    /// <summary>Lets only one of several racing schedulers run each due tick.</summary>
    public ScheduledJob OnOneServer()
    {
        OneServer = true;
        return this;
    }

    /// <summary>Runs the entry even when the application is in maintenance mode.</summary>
    public ScheduledJob EvenInMaintenanceMode()
    {
        RunsInMaintenanceMode = true;
        return this;
    }

    /// <summary>Registers a hook invoked immediately before execution or dispatch.</summary>
    public ScheduledJob Before(Action hook) => Before(Wrap(hook));

    /// <summary>Registers an async hook invoked immediately before execution or dispatch.</summary>
    public ScheduledJob Before(Func<IServiceProvider?, CancellationToken, Task> hook) => AddHook(beforeHooks, hook);

    /// <summary>Registers a hook invoked after execution or dispatch, whether it succeeded or failed.</summary>
    public ScheduledJob After(Action hook) => After(Wrap(hook));

    /// <summary>Registers an async hook invoked after execution or dispatch, whether it succeeded or failed.</summary>
    public ScheduledJob After(Func<IServiceProvider?, CancellationToken, Task> hook) => AddHook(afterHooks, hook);

    /// <summary>Alias for <see cref="After(Action)"/>.</summary>
    public ScheduledJob Then(Action hook) => After(hook);

    /// <summary>Alias for <see cref="After(Func{IServiceProvider?, CancellationToken, Task})"/>.</summary>
    public ScheduledJob Then(Func<IServiceProvider?, CancellationToken, Task> hook) => After(hook);

    /// <summary>Registers a hook invoked when execution or dispatch succeeds.</summary>
    public ScheduledJob OnSuccess(Action hook) => OnSuccess(Wrap(hook));

    /// <summary>Registers an async hook invoked when execution or dispatch succeeds.</summary>
    public ScheduledJob OnSuccess(Func<IServiceProvider?, CancellationToken, Task> hook) => AddHook(successHooks, hook);

    /// <summary>Registers a hook invoked when execution or dispatch throws an exception.</summary>
    public ScheduledJob OnFailure(Action<Exception> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        return OnFailure((_, error, _) => { hook(error); return Task.CompletedTask; });
    }

    /// <summary>Registers an async hook invoked when execution or dispatch throws an exception.</summary>
    public ScheduledJob OnFailure(Func<IServiceProvider?, Exception, CancellationToken, Task> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        failureHooks.Add(hook);
        return this;
    }

    private static Func<IServiceProvider?, CancellationToken, Task> Wrap(Action hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        return (_, _) => { hook(); return Task.CompletedTask; };
    }

    private ScheduledJob AddHook(
        List<Func<IServiceProvider?, CancellationToken, Task>> target,
        Func<IServiceProvider?, CancellationToken, Task> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        target.Add(hook);
        return this;
    }

    internal static TimeOnly ParseTime(string time)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(time);
        return TimeOnly.ParseExact(time.Trim(), TimeFormats, CultureInfo.InvariantCulture);
    }

    internal ScheduledJob Splice((int Index, string Value)[] updates, bool resetSubMinute = false, bool resetLastDay = false)
    {
        Expression = Expression.Splice(updates);
        if (resetSubMinute)
            RepeatSeconds = null;
        if (resetLastDay)
            LastDayOfMonthOnly = false;
        return this;
    }

    internal ScheduledJob SetSubMinute(int seconds)
    {
        if (seconds < 1 || seconds > 30 || 60 % seconds != 0)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Sub-minute interval must divide 60 evenly (1, 2, 3, 4, 5, 6, 10, 12, 15, 20, or 30 seconds).");
        RepeatSeconds = seconds;
        return this;
    }

    internal ScheduledJob SetLastDayOfMonth()
    {
        LastDayOfMonthOnly = true;
        return this;
    }

    /// <summary>Adds a filter that receives the due time as local time of the task.</summary>
    internal ScheduledJob AddInstantFilter(Func<IServiceProvider?, DateTimeOffset, CancellationToken, Task<bool>> filter)
    {
        filters.Add(filter);
        return this;
    }

    /// <summary>Adds a filter that depends only on the local time of the task.</summary>
    internal ScheduledJob AddWindow(Func<DateTimeOffset, bool> window)
    {
        windows.Add(window);
        return AddInstantFilter((_, local, _) => Task.FromResult(window(local)));
    }

    /// <summary>Says whether the time windows of the task contain the instant. Other filters need the services of a run.</summary>
    internal bool IsInWindow(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, Zone);
        return windows.TrueForAll(window => window(local));
    }

    internal bool IsDueAt(DateTimeOffset instant)
    {
        if (!MatchesMinute(instant))
            return false;
        return RepeatSeconds is not { } seconds || instant.Second % seconds == 0;
    }

    internal DateTimeOffset? NextDue(DateTimeOffset after)
    {
        var utc = after.ToUniversalTime();
        if (RepeatSeconds is { } seconds)
        {
            var currentMinute = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, TimeSpan.Zero);
            if (MatchesMinute(currentMinute))
            {
                var nextSecond = ((utc.Second / seconds) + 1) * seconds;
                if (nextSecond < 60)
                    return currentMinute.AddSeconds(nextSecond);
            }
        }

        if (!LastDayOfMonthOnly)
            return Expression.Next(utc, Zone);

        var cursor = utc;
        var limit = utc.AddYears(5);
        while (cursor < limit)
        {
            var candidate = Expression.Next(cursor, Zone);
            if (candidate is null)
                return null;
            if (IsLastDayOfLocalMonth(candidate.Value))
                return candidate;
            cursor = candidate.Value;
        }
        return null;
    }

    internal async Task<bool> ShouldRunAsync(IServiceProvider? services, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        var local = TimeZoneInfo.ConvertTime(instant, Zone);
        foreach (var filter in filters)
        {
            if (!await filter(services, local, cancellationToken).ConfigureAwait(false))
                return false;
        }
        return true;
    }

    internal async Task RunBeforeAsync(IServiceProvider? services, CancellationToken cancellationToken)
    {
        foreach (var hook in beforeHooks)
            await hook(services, cancellationToken).ConfigureAwait(false);
    }

    internal Task RunOnSuccessAsync(IServiceProvider? services, ILogger logger, DateTimeOffset instant, CancellationToken cancellationToken) =>
        ScheduleHooks.RunAsync(successHooks, hook => hook(services, cancellationToken), logger, Name, instant, cancellationToken);

    internal Task RunOnFailureAsync(
        IServiceProvider? services, Exception error, ILogger logger, DateTimeOffset instant, CancellationToken cancellationToken) =>
        ScheduleHooks.RunAsync(failureHooks, hook => hook(services, error, cancellationToken), logger, Name, instant, cancellationToken);

    internal Task RunAfterAsync(IServiceProvider? services, ILogger logger, DateTimeOffset instant, CancellationToken cancellationToken) =>
        ScheduleHooks.RunAsync(afterHooks, hook => hook(services, cancellationToken), logger, Name, instant, cancellationToken);

    private bool MatchesMinute(DateTimeOffset instant) =>
        Expression.IsDue(instant, Zone) && (!LastDayOfMonthOnly || IsLastDayOfLocalMonth(instant));

    private bool IsLastDayOfLocalMonth(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, Zone).DateTime;
        return local.Day == DateTime.DaysInMonth(local.Year, local.Month);
    }
}

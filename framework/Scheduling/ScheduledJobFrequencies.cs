using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>Laravel 13 frequency, calendar, day-of-week, time-window, and environment helpers for <see cref="ScheduledJob"/>.</summary>
public static class ScheduledJobFrequencies
{
    public static ScheduledJob EverySeconds(this ScheduledJob job, int seconds)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.SetSubMinute(seconds);
    }

    public static ScheduledJob EverySecond(this ScheduledJob job) => job.EverySeconds(1);
    public static ScheduledJob EveryTwoSeconds(this ScheduledJob job) => job.EverySeconds(2);
    public static ScheduledJob EveryFiveSeconds(this ScheduledJob job) => job.EverySeconds(5);
    public static ScheduledJob EveryTenSeconds(this ScheduledJob job) => job.EverySeconds(10);
    public static ScheduledJob EveryFifteenSeconds(this ScheduledJob job) => job.EverySeconds(15);
    public static ScheduledJob EveryTwentySeconds(this ScheduledJob job) => job.EverySeconds(20);
    public static ScheduledJob EveryThirtySeconds(this ScheduledJob job) => job.EverySeconds(30);

    public static ScheduledJob EveryTwoMinutes(this ScheduledJob job) => SpliceMinute(job, "*/2");
    public static ScheduledJob EveryThreeMinutes(this ScheduledJob job) => SpliceMinute(job, "*/3");
    public static ScheduledJob EveryFourMinutes(this ScheduledJob job) => SpliceMinute(job, "*/4");
    public static ScheduledJob EveryTenMinutes(this ScheduledJob job) => SpliceMinute(job, "*/10");
    public static ScheduledJob EveryThirtyMinutes(this ScheduledJob job) => SpliceMinute(job, "0,30");

    public static ScheduledJob HourlyAt(this ScheduledJob job, params int[] minutes)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(minutes);
        if (minutes.Length == 0)
            throw new ArgumentException("At least one minute is required.", nameof(minutes));
        foreach (var minute in minutes)
            ValidateRange(minute, 0, 59, nameof(minutes));
        return SpliceMinute(job, string.Join(',', minutes.Select(Format)));
    }

    public static ScheduledJob EveryOddHour(this ScheduledJob job, int minute = 0) => SpliceHourStep(job, minute, "1-23/2");
    public static ScheduledJob EveryTwoHours(this ScheduledJob job, int minute = 0) => SpliceHourStep(job, minute, "*/2");
    public static ScheduledJob EveryThreeHours(this ScheduledJob job, int minute = 0) => SpliceHourStep(job, minute, "*/3");
    public static ScheduledJob EveryFourHours(this ScheduledJob job, int minute = 0) => SpliceHourStep(job, minute, "*/4");
    public static ScheduledJob EverySixHours(this ScheduledJob job, int minute = 0) => SpliceHourStep(job, minute, "*/6");

    public static ScheduledJob At(this ScheduledJob job, string time)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.DailyAt(time);
    }

    public static ScheduledJob TwiceDaily(this ScheduledJob job, int first = 1, int second = 13) =>
        job.TwiceDailyAt(first, second, 0);

    public static ScheduledJob TwiceDailyAt(this ScheduledJob job, int first = 1, int second = 13, int minute = 0)
    {
        ArgumentNullException.ThrowIfNull(job);
        ValidateRange(first, 0, 23, nameof(first));
        ValidateRange(second, 0, 23, nameof(second));
        ValidateRange(minute, 0, 59, nameof(minute));
        return job.Splice([(0, Format(minute)), (1, $"{Format(first)},{Format(second)}")], resetSubMinute: true);
    }

    public static ScheduledJob WeeklyOn(this ScheduledJob job, DayOfWeek day, string time = "0:00") =>
        SpliceAtTime(job, time, resetLastDay: false, (4, Format((int)day)));

    public static ScheduledJob MonthlyOn(this ScheduledJob job, int dayOfMonth = 1, string time = "0:00")
    {
        ValidateRange(dayOfMonth, 1, 31, nameof(dayOfMonth));
        return SpliceAtTime(job, time, resetLastDay: true, (2, Format(dayOfMonth)));
    }

    public static ScheduledJob TwiceMonthly(this ScheduledJob job, int first = 1, int second = 16, string time = "0:00")
    {
        ValidateRange(first, 1, 31, nameof(first));
        ValidateRange(second, 1, 31, nameof(second));
        return SpliceAtTime(job, time, resetLastDay: true, (2, $"{Format(first)},{Format(second)}"));
    }

    public static ScheduledJob LastDayOfMonth(this ScheduledJob job, string time = "0:00") =>
        SpliceAtTime(job, time, resetLastDay: false, (2, "*")).SetLastDayOfMonth();

    public static ScheduledJob Quarterly(this ScheduledJob job) => job.QuarterlyOn(1, "0:00");

    public static ScheduledJob QuarterlyOn(this ScheduledJob job, int dayOfQuarter = 1, string time = "0:00")
    {
        ValidateRange(dayOfQuarter, 1, 31, nameof(dayOfQuarter));
        return SpliceAtTime(job, time, resetLastDay: true, (2, Format(dayOfQuarter)), (3, "1-12/3"));
    }

    public static ScheduledJob Yearly(this ScheduledJob job) => job.YearlyOn(1, 1, "0:00");

    public static ScheduledJob YearlyOn(this ScheduledJob job, int month = 1, int dayOfMonth = 1, string time = "0:00")
    {
        ValidateRange(month, 1, 12, nameof(month));
        ValidateRange(dayOfMonth, 1, 31, nameof(dayOfMonth));
        return SpliceAtTime(job, time, resetLastDay: true, (2, Format(dayOfMonth)), (3, Format(month)));
    }

    public static ScheduledJob Weekdays(this ScheduledJob job) => SpliceDays(job, "1-5");
    public static ScheduledJob Weekends(this ScheduledJob job) => SpliceDays(job, "0,6");
    public static ScheduledJob Sundays(this ScheduledJob job) => SpliceDays(job, "0");
    public static ScheduledJob Mondays(this ScheduledJob job) => SpliceDays(job, "1");
    public static ScheduledJob Tuesdays(this ScheduledJob job) => SpliceDays(job, "2");
    public static ScheduledJob Wednesdays(this ScheduledJob job) => SpliceDays(job, "3");
    public static ScheduledJob Thursdays(this ScheduledJob job) => SpliceDays(job, "4");
    public static ScheduledJob Fridays(this ScheduledJob job) => SpliceDays(job, "5");
    public static ScheduledJob Saturdays(this ScheduledJob job) => SpliceDays(job, "6");

    public static ScheduledJob Days(this ScheduledJob job, params DayOfWeek[] days)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(days);
        if (days.Length == 0)
            throw new ArgumentException("At least one day of week is required.", nameof(days));
        var value = string.Join(',', days.Select(day => (int)day).Distinct().Order().Select(Format));
        return job.Splice([(4, value)]);
    }

    /// <summary>Runs the task only while the local time in <see cref="ScheduledJob.Zone"/> falls within [<paramref name="startTime"/>, <paramref name="endTime"/>].</summary>
    public static ScheduledJob Between(this ScheduledJob job, string startTime, string endTime) =>
        AddTimeWindow(job, startTime, endTime, invert: false);

    /// <summary>Skips the task while the local time in <see cref="ScheduledJob.Zone"/> falls within [<paramref name="startTime"/>, <paramref name="endTime"/>].</summary>
    public static ScheduledJob UnlessBetween(this ScheduledJob job, string startTime, string endTime) =>
        AddTimeWindow(job, startTime, endTime, invert: true);

    /// <summary>Restricts execution to the specified host environment names (case-insensitive).</summary>
    public static ScheduledJob Environments(this ScheduledJob job, params string[] environments)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(environments);
        var allowed = environments
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (allowed.Count == 0)
            throw new ArgumentException("At least one environment name is required.", nameof(environments));
        return job.AddInstantFilter((services, _, _) =>
        {
            var current = services?.GetService<IHostEnvironment>()?.EnvironmentName
                ?? Environment.GetEnvironmentVariable("APP_ENV")
                ?? "Production";
            return Task.FromResult(allowed.Contains(current));
        });
    }

    private static ScheduledJob AddTimeWindow(ScheduledJob job, string startTime, string endTime, bool invert)
    {
        ArgumentNullException.ThrowIfNull(job);
        var start = ScheduledJob.ParseTime(startTime);
        var end = ScheduledJob.ParseTime(endTime);
        return job.AddInstantFilter((_, instant, _) =>
        {
            var local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, job.Zone).DateTime);
            var inside = start <= end
                ? local >= start && local <= end
                : local >= start || local <= end;
            return Task.FromResult(invert ? !inside : inside);
        });
    }

    private static ScheduledJob SpliceAtTime(
        ScheduledJob job, string time, bool resetLastDay, params (int Index, string Value)[] extra)
    {
        ArgumentNullException.ThrowIfNull(job);
        var parsed = ScheduledJob.ParseTime(time);
        var updates = new (int Index, string Value)[extra.Length + 2];
        updates[0] = (0, Format(parsed.Minute));
        updates[1] = (1, Format(parsed.Hour));
        Array.Copy(extra, 0, updates, 2, extra.Length);
        return job.Splice(updates, resetSubMinute: true, resetLastDay: resetLastDay);
    }

    private static ScheduledJob SpliceMinute(ScheduledJob job, string minuteField)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Splice([(0, minuteField)], resetSubMinute: true);
    }

    private static ScheduledJob SpliceHourStep(ScheduledJob job, int minute, string hourField)
    {
        ArgumentNullException.ThrowIfNull(job);
        ValidateRange(minute, 0, 59, nameof(minute));
        return job.Splice([(0, Format(minute)), (1, hourField)], resetSubMinute: true);
    }

    private static ScheduledJob SpliceDays(ScheduledJob job, string dayField)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Splice([(4, dayField)]);
    }

    private static void ValidateRange(int value, int min, int max, string parameterName)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, min, parameterName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, max, parameterName);
    }

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
}

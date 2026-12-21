using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>
/// A five-field cron expression in UTC: minute, hour, day of month, month and day of week.
/// Fields accept <c>*</c>, numbers, ranges, lists and steps on wildcards or ranges. When both day fields are restricted, either may match.
/// </summary>
public sealed class CronExpression
{
    private static readonly (int Min, int Max)[] Bounds = [(0, 59), (0, 23), (1, 31), (1, 12), (0, 7)];
    private readonly bool[][] fields;
    private readonly bool anyDayOfMonth;
    private readonly bool anyDayOfWeek;

    private CronExpression(string text, bool[][] fields, bool anyDayOfMonth, bool anyDayOfWeek)
    {
        Text = text;
        this.fields = fields;
        this.anyDayOfMonth = anyDayOfMonth;
        this.anyDayOfWeek = anyDayOfWeek;
    }

    /// <summary>Gets the expression text.</summary>
    public string Text { get; }

    /// <summary>Parses an expression.</summary>
    /// <param name="text">The expression, such as <c>*/5 * * * *</c>.</param>
    /// <returns>The parsed expression.</returns>
    public static CronExpression Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5)
            throw new FormatException($"Cron expression needs five fields: {text}");
        var fields = parts.Select((part, index) => ParseField(part, Bounds[index].Min, Bounds[index].Max)).ToArray();
        fields[4][0] |= fields[4][7];
        return new CronExpression(string.Join(' ', parts), fields, parts[2] == "*", parts[4] == "*");
    }

    /// <summary>Checks whether the expression matches a minute in UTC.</summary>
    /// <param name="time">The time, converted to UTC.</param>
    /// <returns>True when due.</returns>
    public bool IsDue(DateTimeOffset time) => IsDue(time, TimeZoneInfo.Utc);

    /// <summary>Checks whether the expression matches a minute in the given time zone.</summary>
    /// <param name="time">The instant to check.</param>
    /// <param name="timeZone">The time zone in which to evaluate the expression.</param>
    /// <returns>True when due.</returns>
    public bool IsDue(DateTimeOffset time, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        var local = TimeZoneInfo.ConvertTime(time, timeZone).DateTime;
        return fields[0][local.Minute] && fields[1][local.Hour] && fields[3][local.Month] && DayMatches(local);
    }

    /// <summary>Finds the next due minute strictly after a time in UTC.</summary>
    /// <param name="after">The starting time.</param>
    /// <returns>The next due minute in UTC, or null when none falls within five years.</returns>
    public DateTimeOffset? Next(DateTimeOffset after) => Next(after, TimeZoneInfo.Utc);

    /// <summary>Finds the next due minute strictly after a time, evaluated in the given time zone.</summary>
    /// <param name="after">The starting time.</param>
    /// <param name="timeZone">The time zone in which to evaluate the expression.</param>
    /// <returns>The next due minute in UTC, or null when none falls within five years.</returns>
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        var start = after.ToUniversalTime();
        var time = new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, TimeSpan.Zero).AddMinutes(1);
        var limit = time.AddYears(5);
        while (time < limit)
        {
            if (IsDue(time, timeZone))
                return time;
            time = Advance(time, timeZone);
        }
        return null;
    }

    private DateTimeOffset Advance(DateTimeOffset time, TimeZoneInfo timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(time, timeZone).DateTime;
        if (!fields[3][local.Month] || !DayMatches(local))
            return timeZone.Equals(TimeZoneInfo.Utc)
                ? new DateTimeOffset(time.Date.AddDays(1), TimeSpan.Zero)
                : local.Hour < 21 ? time.AddHours(21 - local.Hour) : time.AddMinutes(1);
        return time.AddMinutes(1);
    }

    private bool DayMatches(DateTime utc)
    {
        var dayOfMonth = fields[2][utc.Day];
        var dayOfWeek = fields[4][(int)utc.DayOfWeek];
        if (anyDayOfMonth || anyDayOfWeek)
            return dayOfMonth && dayOfWeek;
        return dayOfMonth || dayOfWeek;
    }

    private static bool[] ParseField(string field, int min, int max)
    {
        var allowed = new bool[max + 1];
        foreach (var item in field.Split(','))
        {
            var (range, step) = SplitStep(item);
            var (from, to) = range == "*" ? (min, max) : ParseRange(range);
            if (from < min || to > max || from > to || step < 1)
                throw new FormatException($"Invalid cron field: {field}");
            // Oversized steps select one offset within the full field, even for an explicit range.
            if (step > max)
            {
                allowed[min + step % (max - min + 1)] = true;
                continue;
            }
            for (var value = from; value <= to; value += step)
                allowed[value] = true;
        }
        return allowed;
    }

    private static (string Range, int Step) SplitStep(string item)
    {
        var slash = item.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0)
            return (item, 1);
        var range = item[..slash];
        if (range != "*" && !range.Contains('-', StringComparison.Ordinal))
            throw new FormatException($"Invalid cron step: {item}");
        return (range, Number(item[(slash + 1)..]));
    }

    private static (int From, int To) ParseRange(string range)
    {
        var dash = range.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
            return (Number(range[..dash]), Number(range[(dash + 1)..]));
        var value = Number(range);
        return (value, value);
    }

    private static int Number(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new FormatException($"Invalid cron number: {text}");
}

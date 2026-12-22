using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Fluent builder for date and timestamp validation constraints:
/// <c>after</c>, <c>after_or_equal</c>, <c>before</c>, <c>before_or_equal</c>, <c>date_equals</c>, <c>between</c>,
/// and <see cref="TimeProvider"/>-aware <c>today</c>/<c>beforeToday</c>/<c>afterToday</c>/<c>past</c>/<c>future</c>.
/// </summary>
public sealed class DateRule<T, TDate>
    where TDate : struct, IComparable<TDate>
{
    internal List<(DateComparisonKind Kind, Func<T, TDate?> Expected, string? Label, bool DateOnly)> Checks { get; } = [];

    /// <summary>Requires the value to be strictly after <paramref name="target"/>.</summary>
    public DateRule<T, TDate> After(TDate target) => Add(DateComparisonKind.After, _ => target);

    /// <summary>Requires the value to be strictly after <paramref name="other"/>.</summary>
    public DateRule<T, TDate> After(Func<T, TDate?> other) => Add(DateComparisonKind.After, other);

    /// <summary>Requires the value to be on or after <paramref name="target"/>.</summary>
    public DateRule<T, TDate> AfterOrEqual(TDate target) => Add(DateComparisonKind.AfterOrEqual, _ => target);

    /// <summary>Requires the value to be on or after <paramref name="other"/>.</summary>
    public DateRule<T, TDate> AfterOrEqual(Func<T, TDate?> other) => Add(DateComparisonKind.AfterOrEqual, other);

    /// <summary>Requires the value to be strictly before <paramref name="target"/>.</summary>
    public DateRule<T, TDate> Before(TDate target) => Add(DateComparisonKind.Before, _ => target);

    /// <summary>Requires the value to be strictly before <paramref name="other"/>.</summary>
    public DateRule<T, TDate> Before(Func<T, TDate?> other) => Add(DateComparisonKind.Before, other);

    /// <summary>Requires the value to be on or before <paramref name="target"/>.</summary>
    public DateRule<T, TDate> BeforeOrEqual(TDate target) => Add(DateComparisonKind.BeforeOrEqual, _ => target);

    /// <summary>Requires the value to be on or before <paramref name="other"/>.</summary>
    public DateRule<T, TDate> BeforeOrEqual(Func<T, TDate?> other) => Add(DateComparisonKind.BeforeOrEqual, other);

    /// <summary>Requires the value to equal <paramref name="target"/>.</summary>
    public DateRule<T, TDate> EqualTo(TDate target) => Add(DateComparisonKind.Equals, _ => target);

    /// <summary>Requires the value to fall inclusively between <paramref name="start"/> and <paramref name="end"/>.</summary>
    public DateRule<T, TDate> Between(TDate start, TDate end) => AfterOrEqual(start).BeforeOrEqual(end);

    /// <summary>Requires the date to equal today (UTC date from <paramref name="clock"/>).</summary>
    public DateRule<T, TDate> Today(TimeProvider? clock = null) => AddToday(DateComparisonKind.Equals, clock);

    /// <summary>Requires the date to be strictly before today.</summary>
    public DateRule<T, TDate> BeforeToday(TimeProvider? clock = null) => AddToday(DateComparisonKind.Before, clock);

    /// <summary>Requires the date to be on or before today.</summary>
    public DateRule<T, TDate> BeforeOrEqualToday(TimeProvider? clock = null) => AddToday(DateComparisonKind.BeforeOrEqual, clock);

    /// <summary>Requires the date to be strictly after today.</summary>
    public DateRule<T, TDate> AfterToday(TimeProvider? clock = null) => AddToday(DateComparisonKind.After, clock);

    /// <summary>Requires the date to be on or after today.</summary>
    public DateRule<T, TDate> AfterOrEqualToday(TimeProvider? clock = null) => AddToday(DateComparisonKind.AfterOrEqual, clock);

    /// <summary>Requires the timestamp to be strictly in the past relative to <paramref name="clock"/>.</summary>
    public DateRule<T, TDate> Past(TimeProvider? clock = null) => AddNow(DateComparisonKind.Before, clock);

    /// <summary>Requires the timestamp to be strictly in the future relative to <paramref name="clock"/>.</summary>
    public DateRule<T, TDate> Future(TimeProvider? clock = null) => AddNow(DateComparisonKind.After, clock);

    private DateRule<T, TDate> Add(DateComparisonKind kind, Func<T, TDate?> provider, string? label = null, bool dateOnly = false)
    {
        ArgumentNullException.ThrowIfNull(provider);
        Checks.Add((kind, provider, label, dateOnly));
        return this;
    }

    private DateRule<T, TDate> AddToday(DateComparisonKind kind, TimeProvider? clock) =>
        Add(kind, _ => ResolveNow(clock ?? TimeProvider.System, dateOnly: true), "today", dateOnly: true);

    private DateRule<T, TDate> AddNow(DateComparisonKind kind, TimeProvider? clock) =>
        Add(kind, _ => ResolveNow(clock ?? TimeProvider.System, dateOnly: false), "now", dateOnly: false);

    private static TDate? ResolveNow(TimeProvider clock, bool dateOnly)
    {
        var now = clock.GetUtcNow();
        object value = typeof(TDate) switch
        {
            var t when t == typeof(DateOnly) => DateOnly.FromDateTime(now.UtcDateTime),
            var t when t == typeof(DateTimeOffset) => dateOnly ? new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero) : now,
            var t when t == typeof(DateTime) => dateOnly ? now.UtcDateTime.Date : now.UtcDateTime,
            _ => throw new InvalidOperationException($"Relative date checks do not support {typeof(TDate).Name}."),
        };
        return (TDate)value;
    }
}

namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>Rule.Date()</c> constraints.</summary>
public sealed class DateConstraintRule() : RuleDescriptor("date")
{
    private readonly List<string> formats = [];
    private readonly List<DateConstraint> constraints = [];

    /// <summary>Exact date/time formats required when configured via <see cref="Format"/>.</summary>
    public IReadOnlyList<string> Formats => formats;

    /// <summary>Ordered date comparison constraints.</summary>
    public IReadOnlyList<DateConstraint> Constraints => constraints;

    /// <summary>Requires the value to match at least one of <paramref name="dateFormats"/>.</summary>
    public DateConstraintRule Format(params string[] dateFormats)
    {
        ArgumentNullException.ThrowIfNull(dateFormats);
        formats.AddRange(dateFormats.Where(static f => !string.IsNullOrWhiteSpace(f)));
        return this;
    }

    /// <summary>Requires the date to be strictly before <paramref name="date"/>.</summary>
    public DateConstraintRule Before(string date) => Add("before", date);

    /// <summary>Requires the date to be on or before <paramref name="date"/>.</summary>
    public DateConstraintRule BeforeOrEqual(string date) => Add("before_or_equal", date);

    /// <summary>Requires the date to be strictly after <paramref name="date"/>.</summary>
    public DateConstraintRule After(string date) => Add("after", date);

    /// <summary>Requires the date to be on or after <paramref name="date"/>.</summary>
    public DateConstraintRule AfterOrEqual(string date) => Add("after_or_equal", date);

    /// <summary>Requires the date to equal <paramref name="date"/>.</summary>
    public DateConstraintRule Equals(string date) => Add("date_equals", date);

    /// <summary>Requires the date to be strictly before today (UTC).</summary>
    public DateConstraintRule BeforeToday() => Add("before", "today");

    /// <summary>Requires the date to be on or before today (UTC).</summary>
    public DateConstraintRule BeforeOrEqualToday() => Add("before_or_equal", "today");

    /// <summary>Requires the date to be strictly after today (UTC).</summary>
    public DateConstraintRule AfterToday() => Add("after", "today");

    /// <summary>Requires the date to be on or after today (UTC).</summary>
    public DateConstraintRule AfterOrEqualToday() => Add("after_or_equal", "today");

    /// <summary>Requires the date to equal today (UTC).</summary>
    public DateConstraintRule Today() => Add("date_equals", "today");

    /// <summary>Requires the date to fall inclusively between <paramref name="start"/> and <paramref name="end"/>.</summary>
    public DateConstraintRule Between(string start, string end) => AfterOrEqual(start).BeforeOrEqual(end);

    private DateConstraintRule Add(string op, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        constraints.Add(new DateConstraint(op, target));
        return this;
    }
}

using FluentValidation;
using Larasharp.Framework.Validation.Rules;
using Larasharp.Framework.Validation.Validators;
using System.Collections;

namespace Larasharp.Framework.Validation;

/// <summary>Compiles size, bound, numeric, type, and cross-field comparison rules.</summary>
internal static class BoundRuleCompiler
{
    public static IRuleBuilderOptions<T, TProperty>? TryApply<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        IReadOnlyDictionary<string, string> attributes,
        bool treatAsNumeric,
        bool skipEmpty) =>
        Dispatch<T, TProperty>.Handlers.TryGetValue(descriptor.Name, out var handler)
            ? handler(rule, descriptor, fieldKey, attributes, treatAsNumeric, skipEmpty)
            : null;

    private static IRuleBuilderOptions<T, TProperty> ApplyBound<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        BoundKind kind,
        bool treatAsNumeric,
        bool skipEmpty)
    {
        var value = RuleArgumentValidator.ParseRequiredDecimal(descriptor, 0, fieldKey);
        if (typeof(TProperty) == typeof(string) && !treatAsNumeric)
        {
            var length = ValidateLengthBound(value, descriptor.Name, fieldKey);
            return SelectBound<T, TProperty, string?>((IRuleBuilder<T, string?>)(object)rule, kind,
                r => r.MinimumLength(length), r => r.MaximumLength(length), r => r.Length(length));
        }

        if (typeof(IFormFile).IsAssignableFrom(typeof(TProperty)))
        {
            var bytes = checked((long)(ValidateNonNegative(value, descriptor.Name, fieldKey) * 1024m));
            return SelectBound<T, TProperty, IFormFile?>((IRuleBuilder<T, IFormFile?>)(object)rule, kind,
                r => r.MinFileSize(bytes), r => r.MaxFileSize(bytes), r => r.ExactFileSize(bytes));
        }

        if (typeof(IEnumerable).IsAssignableFrom(typeof(TProperty)) && typeof(TProperty) != typeof(string))
        {
            var count = ValidateLengthBound(value, descriptor.Name, fieldKey);
            return SelectBound<T, TProperty, IEnumerable?>((IRuleBuilder<T, IEnumerable?>)(object)rule, kind,
                r => r.MinItems(count), r => r.MaxItems(count), r => r.ExactItems(count));
        }

        return ApplyNumericBound(rule, value, descriptor.Name, fieldKey, kind, skipEmpty);
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyNumericBound<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        decimal value,
        string ruleName,
        string fieldKey,
        BoundKind kind,
        bool skipEmpty)
    {
        var underlying = Nullable.GetUnderlyingType(typeof(TProperty)) ?? typeof(TProperty);
        if (underlying == typeof(short)) return ApplyComparableBound<T, TProperty, short>(rule, ToIntRange<short>(value, short.MinValue, short.MaxValue, ruleName, fieldKey), kind);
        if (underlying == typeof(int)) return ApplyComparableBound<T, TProperty, int>(rule, ToIntRange<int>(value, int.MinValue, int.MaxValue, ruleName, fieldKey), kind);
        if (underlying == typeof(long)) return ApplyComparableBound<T, TProperty, long>(rule, ToIntRange<long>(value, long.MinValue, long.MaxValue, ruleName, fieldKey), kind);
        if (underlying == typeof(decimal)) return ApplyComparableBound<T, TProperty, decimal>(rule, value, kind);
        if (underlying == typeof(double)) return ApplyComparableBound<T, TProperty, double>(rule, (double)value, kind);
        if (underlying == typeof(float)) return ApplyComparableBound<T, TProperty, float>(rule, (float)value, kind);

        return rule.Must(v => v is null || (skipEmpty && v is string s && s.Length == 0) || CompareValue(v, value, kind))
            .WithMessage(kind switch
            {
                BoundKind.Min => $"The {{PropertyName}} field must be at least {value}.",
                BoundKind.Max => $"The {{PropertyName}} field must not be greater than {value}.",
                _ => $"The {{PropertyName}} field must be {value}.",
            });
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyBetween<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        bool treatAsNumeric,
        bool skipEmpty)
    {
        var min = RuleArgumentValidator.ParseRequiredDecimal(descriptor, 0, fieldKey);
        var max = RuleArgumentValidator.ParseRequiredDecimal(descriptor, 1, fieldKey);
        if (typeof(TProperty) == typeof(string) && !treatAsNumeric)
        {
            var lo = ValidateLengthBound(min, "between", fieldKey);
            var hi = ValidateLengthBound(max, "between", fieldKey);
            return (IRuleBuilderOptions<T, TProperty>)(object)((IRuleBuilder<T, string?>)(object)rule).Length(lo, hi);
        }

        if (typeof(IFormFile).IsAssignableFrom(typeof(TProperty)))
        {
            var lo = checked((long)(ValidateNonNegative(min, "between", fieldKey) * 1024m));
            var hi = checked((long)(ValidateNonNegative(max, "between", fieldKey) * 1024m));
            return (IRuleBuilderOptions<T, TProperty>)(object)((IRuleBuilder<T, IFormFile?>)(object)rule).FileSizeBetween(lo, hi);
        }

        if (typeof(IEnumerable).IsAssignableFrom(typeof(TProperty)) && typeof(TProperty) != typeof(string))
        {
            var lo = ValidateLengthBound(min, "between", fieldKey);
            var hi = ValidateLengthBound(max, "between", fieldKey);
            return (IRuleBuilderOptions<T, TProperty>)(object)((IRuleBuilder<T, IEnumerable?>)(object)rule).ItemsBetween(lo, hi);
        }

        return ApplyNumericBetween(rule, min, max, fieldKey, skipEmpty);
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyNumericBetween<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        decimal min,
        decimal max,
        string fieldKey,
        bool skipEmpty)
    {
        var underlying = Nullable.GetUnderlyingType(typeof(TProperty)) ?? typeof(TProperty);
        if (underlying == typeof(short)) return ApplyComparableBetween<T, TProperty, short>(rule, ToIntRange<short>(min, short.MinValue, short.MaxValue, "between", fieldKey), ToIntRange<short>(max, short.MinValue, short.MaxValue, "between", fieldKey));
        if (underlying == typeof(int)) return ApplyComparableBetween<T, TProperty, int>(rule, ToIntRange<int>(min, int.MinValue, int.MaxValue, "between", fieldKey), ToIntRange<int>(max, int.MinValue, int.MaxValue, "between", fieldKey));
        if (underlying == typeof(long)) return ApplyComparableBetween<T, TProperty, long>(rule, ToIntRange<long>(min, long.MinValue, long.MaxValue, "between", fieldKey), ToIntRange<long>(max, long.MinValue, long.MaxValue, "between", fieldKey));
        if (underlying == typeof(decimal)) return ApplyComparableBetween<T, TProperty, decimal>(rule, min, max);
        if (underlying == typeof(double)) return ApplyComparableBetween<T, TProperty, double>(rule, (double)min, (double)max);
        if (underlying == typeof(float)) return ApplyComparableBetween<T, TProperty, float>(rule, (float)min, (float)max);

        return rule.Must(v => v is null || (skipEmpty && v is string s && s.Length == 0)
                || (CompareValue(v, min, BoundKind.Min) && CompareValue(v, max, BoundKind.Max)))
            .WithMessage($"The {{PropertyName}} field must be between {min} and {max}.");
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyComparableBound<T, TProperty, TValue>(
        IRuleBuilder<T, TProperty> rule,
        TValue value,
        BoundKind kind)
        where TValue : struct, IComparable<TValue>, IComparable =>
        typeof(TProperty) == typeof(TValue)
            ? SelectBound<T, TProperty, TValue>((IRuleBuilder<T, TValue>)(object)rule, kind,
                r => r.GreaterThanOrEqualTo(value), r => r.LessThanOrEqualTo(value), r => r.Equal(value))
            : SelectBound<T, TProperty, TValue?>((IRuleBuilder<T, TValue?>)(object)rule, kind,
                r => r.GreaterThanOrEqualTo(value), r => r.LessThanOrEqualTo(value), r => r.Equal(value));

    private static IRuleBuilderOptions<T, TProperty> ApplyComparableBetween<T, TProperty, TValue>(
        IRuleBuilder<T, TProperty> rule,
        TValue min,
        TValue max)
        where TValue : struct, IComparable<TValue>, IComparable =>
        typeof(TProperty) == typeof(TValue)
            ? (IRuleBuilderOptions<T, TProperty>)(object)((IRuleBuilder<T, TValue>)(object)rule).InclusiveBetween(min, max)
            : (IRuleBuilderOptions<T, TProperty>)(object)((IRuleBuilder<T, TValue?>)(object)rule).InclusiveBetween(min, max);

    private static IRuleBuilderOptions<T, TProperty> SelectBound<T, TProperty, TTarget>(
        IRuleBuilder<T, TTarget> target,
        BoundKind kind,
        Func<IRuleBuilder<T, TTarget>, IRuleBuilderOptions<T, TTarget>> min,
        Func<IRuleBuilder<T, TTarget>, IRuleBuilderOptions<T, TTarget>> max,
        Func<IRuleBuilder<T, TTarget>, IRuleBuilderOptions<T, TTarget>> exact) =>
        (IRuleBuilderOptions<T, TProperty>)(object)(kind switch
        {
            BoundKind.Min => min(target),
            BoundKind.Max => max(target),
            _ => exact(target),
        });

    private static IRuleBuilderOptions<T, TProperty> ApplyFieldCompare<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string op,
        NamedRule descriptor,
        string fieldKey,
        IReadOnlyDictionary<string, string> attributes,
        bool treatAsNumeric,
        bool skipEmpty)
    {
        var other = RuleArgumentValidator.ParseRequiredString(descriptor, 0, fieldKey);
        var otherLabel = attributes.TryGetValue(other, out var attr) ? attr : other.Replace('_', ' ');
        return rule.SetValidator(new NamedFieldComparisonValidator<T, TProperty>(op, other, otherLabel, treatAsNumeric, skipEmpty));
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyNumeric<T, TProperty>(IRuleBuilder<T, TProperty> rule, bool skipEmpty) =>
        ApplyStringOrPredicate(rule,
            r => skipEmpty
                ? r.SetValidator(new StringPredicateValidator<T>("NumericValidator", static v => v.Length == 0 || decimal.TryParse(v, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _)))
                : r.Numeric(),
            static v => RulePattern.TryToFiniteDouble(v, out _), "The {PropertyName} field must be a number.", skipEmpty);

    private static IRuleBuilderOptions<T, TProperty> ApplyInteger<T, TProperty>(IRuleBuilder<T, TProperty> rule, bool skipEmpty) =>
        ApplyStringOrPredicate(rule,
            r => skipEmpty
                ? r.SetValidator(new StringPredicateValidator<T>("IntegerValidator", static v => v.Length == 0 || long.TryParse(v, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out _)))
                : r.WholeNumber(),
            IsIntegerValue, "The {PropertyName} field must be an integer.", skipEmpty);

    private static IRuleBuilderOptions<T, TProperty> ApplyStringOrPredicate<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        Func<IRuleBuilder<T, string?>, IRuleBuilderOptions<T, string?>> onString,
        Func<object, bool> predicate,
        string message,
        bool skipEmpty) =>
        typeof(TProperty) == typeof(string)
            ? (IRuleBuilderOptions<T, TProperty>)(object)onString((IRuleBuilder<T, string?>)(object)rule)
            : rule.Must(v => v is null || (skipEmpty && v is string s && s.Length == 0) || predicate(v)).WithMessage(message);

    private static IRuleBuilderOptions<T, TProperty> ApplyArray<T, TProperty>(IRuleBuilder<T, TProperty> rule, NamedRule descriptor)
    {
        var allowed = descriptor.Arguments
            .Select(static a => a?.ToString())
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .Select(static s => s!)
            .ToHashSet(StringComparer.Ordinal);
        return rule.Must(value => IsValidArray(value, allowed))
            .WithMessage("The {PropertyName} field must be an array.");
    }

    private static bool IsValidArray(object? value, HashSet<string> allowed)
    {
        if (value is null) return true;
        if (value is not IEnumerable || value is string) return false;
        if (allowed.Count == 0 || value is not IDictionary dict) return true;
        foreach (var key in dict.Keys)
        {
            if (!allowed.Contains(key?.ToString() ?? string.Empty))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIntegerValue(object value) =>
        value is byte or sbyte or short or ushort or int or uint or long or ulong
        || (value is string s && long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _));

    private static bool CompareValue(object value, decimal expected, BoundKind kind) =>
        RulePattern.TryCompareToDecimal(value, expected, out var order) && kind switch
        {
            BoundKind.Min => order >= 0,
            BoundKind.Max => order <= 0,
            _ => order == 0,
        };

    private static int ValidateLengthBound(decimal value, string ruleName, string fieldKey)
    {
        if (decimal.Truncate(value) != value || value < 0 || value > int.MaxValue)
        {
            throw new ArgumentException($"Rule '{ruleName}' on field '{fieldKey}' requires a non-negative integer bound, got '{value}'.");
        }

        return (int)value;
    }

    private static decimal ValidateNonNegative(decimal value, string ruleName, string fieldKey) =>
        value < 0
            ? throw new ArgumentException($"Rule '{ruleName}' on field '{fieldKey}' requires a non-negative bound, got '{value}'.")
            : value;

    private static TValue ToIntRange<TValue>(decimal value, long min, long max, string ruleName, string fieldKey)
        where TValue : struct
    {
        if (decimal.Truncate(value) != value || value < min || value > max)
        {
            throw new ArgumentException($"Rule '{ruleName}' on field '{fieldKey}' requires an integer within [{min}, {max}], got '{value}'.");
        }

        return (TValue)Convert.ChangeType(value, typeof(TValue), System.Globalization.CultureInfo.InvariantCulture);
    }

    private enum BoundKind { Min, Max, Exact }

    private delegate IRuleBuilderOptions<T, TProperty> Handler<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        IReadOnlyDictionary<string, string> attributes,
        bool treatAsNumeric,
        bool skipEmpty);

    private static class Dispatch<T, TProperty>
    {
        public static readonly Dictionary<string, Handler<T, TProperty>> Handlers = new(StringComparer.Ordinal)
        {
            ["min"] = static (r, d, f, _, num, skip) => ApplyBound(r, d, f, BoundKind.Min, num, skip),
            ["max"] = static (r, d, f, _, num, skip) => ApplyBound(r, d, f, BoundKind.Max, num, skip),
            ["size"] = static (r, d, f, _, num, skip) => ApplyBound(r, d, f, BoundKind.Exact, num, skip),
            ["between"] = static (r, d, f, _, num, skip) => ApplyBetween(r, d, f, num, skip),
            ["gt"] = static (r, d, f, a, num, skip) => ApplyFieldCompare(r, "gt", d, f, a, num, skip),
            ["gte"] = static (r, d, f, a, num, skip) => ApplyFieldCompare(r, "gte", d, f, a, num, skip),
            ["lt"] = static (r, d, f, a, num, skip) => ApplyFieldCompare(r, "lt", d, f, a, num, skip),
            ["lte"] = static (r, d, f, a, num, skip) => ApplyFieldCompare(r, "lte", d, f, a, num, skip),
            ["multiple_of"] = static (r, d, f, _, _, _) => r.MultipleOf(RuleArgumentValidator.ParseRequiredDecimal(d, 0, f)),
            ["decimal"] = static (r, d, f, _, _, _) => d.Arguments.Count > 1
                ? r.DecimalPlaces(RuleArgumentValidator.ParseRequiredInt(d, 0, f, 0), RuleArgumentValidator.ParseRequiredInt(d, 1, f, 0))
                : r.DecimalPlaces(RuleArgumentValidator.ParseRequiredInt(d, 0, f, 0)),
            ["digits"] = static (r, d, f, _, _, _) => r.Digits(RuleArgumentValidator.ParseRequiredInt(d, 0, f, 1)),
            ["digits_between"] = static (r, d, f, _, _, _) => r.DigitsBetween(RuleArgumentValidator.ParseRequiredInt(d, 0, f, 1), RuleArgumentValidator.ParseRequiredInt(d, 1, f, 1)),
            ["min_digits"] = static (r, d, f, _, _, _) => r.MinDigits(RuleArgumentValidator.ParseRequiredInt(d, 0, f, 1)),
            ["max_digits"] = static (r, d, f, _, _, _) => r.MaxDigits(RuleArgumentValidator.ParseRequiredInt(d, 0, f, 1)),
            ["string"] = static (r, _, _, _, _, _) => r.Must(static value => value is null or string).WithMessage("The {PropertyName} field must be a string."),
            ["numeric"] = static (r, _, _, _, _, skip) => ApplyNumeric(r, skip),
            ["integer"] = static (r, _, _, _, _, skip) => ApplyInteger(r, skip),
            ["array"] = static (r, d, _, _, _, _) => ApplyArray(r, d),
            ["list"] = static (r, _, _, _, _, _) => r.Must(static value => value is null || (value is IEnumerable and not string and not IDictionary && value is not IReadOnlyDictionary<string, object?>))
                .WithMessage("The {PropertyName} field must be a list."),
        };
    }
}

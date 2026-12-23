using FluentValidation;
using FluentValidation.Validators;
using System.Collections;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Compares a field against another named field for <c>same</c>, <c>different</c>, <c>confirmed</c>, <c>gt</c>, <c>gte</c>, <c>lt</c>, and <c>lte</c>.</summary>
internal sealed class NamedFieldComparisonValidator<T, TProperty>(
    string op,
    string otherField,
    string otherDisplayName,
    bool treatAsNumeric = false,
    bool skipEmpty = false) : PropertyValidator<T, TProperty>
{
    private static readonly Dictionary<string, string> ValidatorNames = new(StringComparer.Ordinal)
    {
        ["same"] = "SameValidator",
        ["different"] = "DifferentValidator",
        ["confirmed"] = "ConfirmedValidator",
        ["gt"] = "GreaterThanValidator",
        ["gte"] = "GreaterThanOrEqualValidator",
        ["lt"] = "LessThanValidator",
        ["lte"] = "LessThanOrEqualValidator",
    };

    public override string Name => ValidatorNames.GetValueOrDefault(op, "PredicateValidator");

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value is string s && s.Length == 0))
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("OtherProperty", otherDisplayName);
        context.MessageFormatter.AppendArgument("ComparisonValue", otherDisplayName);

        if (op is "same" or "confirmed")
        {
            return FieldAccessor.TryGetValue(context.InstanceToValidate, otherField, out var other)
                && FieldAccessor.ValuesEqual(value, other);
        }

        if (op == "different")
        {
            return !FieldAccessor.TryGetValue(context.InstanceToValidate, otherField, out var other)
                || !FieldAccessor.ValuesEqual(value, other);
        }

        return EvaluateOrder(context.InstanceToValidate, value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private bool EvaluateOrder(T instance, TProperty value)
    {
        if (!FieldAccessor.TryGetValue(instance, otherField, out var other) || other is null)
        {
            return false;
        }

        if (!TryCompareSize(value!, other, treatAsNumeric, out var order))
        {
            return false;
        }

        return op switch
        {
            "gt" => order > 0,
            "gte" => order >= 0,
            "lt" => order < 0,
            "lte" => order <= 0,
            _ => false,
        };
    }

    private static bool TryCompareSize(object left, object right, bool numericHint, out int order)
    {
        if (numericHint || (RulePattern.IsNumericType(left.GetType()) && RulePattern.IsNumericType(right.GetType())))
            return RulePattern.TryCompareNumbers(left, right, out order);

        return TryCompareNonNumeric(left, right, out order);
    }

    private static bool TryCompareNonNumeric(object left, object right, out int order)
    {
        if (left is IFormFile leftFile && right is IFormFile rightFile)
        {
            order = leftFile.Length.CompareTo(rightFile.Length);
            return true;
        }

        if (left is string leftText && right is string rightText)
        {
            order = leftText.Length.CompareTo(rightText.Length);
            return true;
        }

        if (left is IEnumerable leftItems and not string && right is IEnumerable rightItems and not string)
        {
            order = CountItems(leftItems).CompareTo(CountItems(rightItems));
            return true;
        }

        order = 0;
        return false;
    }

    private static int CountItems(IEnumerable items)
    {
        if (items is ICollection collection)
        {
            return collection.Count;
        }

        var count = 0;
        foreach (var _ in items)
        {
            count++;
        }

        return count;
    }
}

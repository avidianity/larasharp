using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using System.Collections;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a collection count falls outside an inclusive range (or exact count when min equals max).</summary>
internal sealed class ItemsRangeValidator<T, TCollection> : PropertyValidator<T, TCollection>, IMinItemsValidator, IMaxItemsValidator
    where TCollection : IEnumerable?
{
    private readonly bool exact;

    public ItemsRangeValidator(int min, int max, bool exact)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(min);
        if (max < min)
        {
            throw new ArgumentOutOfRangeException(nameof(max), max, "Maximum item count must not be less than minimum.");
        }

        Min = min;
        Max = max;
        this.exact = exact;
    }

    public override string Name => exact ? "ExactItemsValidator" : "ItemsBetweenValidator";

    public int Min { get; }

    public int Max { get; }

    public override bool IsValid(ValidationContext<T> context, TCollection value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        if (exact)
        {
            context.MessageFormatter.AppendArgument("ExactItems", Min);
        }
        else
        {
            context.MessageFormatter.AppendArgument("MinItems", Min);
            context.MessageFormatter.AppendArgument("MaxItems", Max);
        }

        var count = 0;
        foreach (var _ in value)
        {
            if (count == Max)
            {
                return false;
            }

            count++;
        }

        return count >= Min;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using System.Collections;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a collection holds fewer than a fixed number of items.</summary>
internal sealed class MinItemsValidator<T, TCollection> : PropertyValidator<T, TCollection>, IMinItemsValidator
    where TCollection : IEnumerable?
{
    public int Min { get; }

    public override string Name => "MinItemsValidator";

    private MinItemsValidator(int min) => Min = min;

    public static MinItemsValidator<T, TCollection> Create(int min)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(min);
        return new(min);
    }

    public override bool IsValid(ValidationContext<T> context, TCollection value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || Min == 0)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("MinItems", Min);
        return HasAtLeast(value, Min);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static bool HasAtLeast(IEnumerable items, int min)
    {
        if (items is ICollection collection)
        {
            return collection.Count >= min;
        }

        var enumerator = items.GetEnumerator();
        using var disposable = enumerator as IDisposable;
        for (var seen = 0; seen < min; seen++)
        {
            if (!enumerator.MoveNext())
            {
                return false;
            }
        }

        return true;
    }
}

using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using System.Collections;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a collection contains duplicate items.</summary>
internal sealed class UniqueItemsValidator<T, TCollection>(IEqualityComparer? comparer)
    : PropertyValidator<T, TCollection>, IUniqueItemsValidator
    where TCollection : IEnumerable?
{
    private readonly IEqualityComparer<object?>? adapter = comparer is null ? null : new ComparerAdapter(comparer);

    public override string Name => "UniqueItemsValidator";

    public override bool IsValid(ValidationContext<T> context, TCollection value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        var seen = new HashSet<object?>(adapter);
        foreach (var item in value)
        {
            if (!seen.Add(item))
            {
                return false;
            }
        }

        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private sealed class ComparerAdapter(IEqualityComparer inner) : IEqualityComparer<object?>
    {
        public new bool Equals(object? x, object? y) => inner.Equals(x, y);

        public int GetHashCode(object obj) => inner.GetHashCode(obj);
    }
}

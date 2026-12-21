using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a non-null value is in the disallowed set.</summary>
internal sealed class DisallowedValuesValidator<T, TProperty> : PropertyValidator<T, TProperty>
{
    private readonly HashSet<TProperty> disallowed;

    public DisallowedValuesValidator(IEnumerable<TProperty> disallowed, IEqualityComparer<TProperty>? comparer)
    {
        ArgumentNullException.ThrowIfNull(disallowed);
        this.disallowed = new HashSet<TProperty>(disallowed, comparer);
    }

    public override string Name => "NotInValidator";

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || !disallowed.Contains(value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

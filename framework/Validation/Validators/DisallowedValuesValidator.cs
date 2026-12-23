using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a non-null value is in the disallowed set.</summary>
internal sealed class DisallowedValuesValidator<T, TProperty> : PropertyValidator<T, TProperty>
{
    private readonly HashSet<TProperty> disallowed;
    private readonly bool skipEmpty;

    public DisallowedValuesValidator(IEnumerable<TProperty> disallowed, IEqualityComparer<TProperty>? comparer, bool skipEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(disallowed);
        this.disallowed = new HashSet<TProperty>(disallowed, comparer);
        this.skipEmpty = skipEmpty;
    }

    public override string Name => "NotInValidator";

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || (skipEmpty && value is string text && text.Length == 0) || !disallowed.Contains(value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

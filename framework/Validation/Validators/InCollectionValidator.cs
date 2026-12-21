using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a non-null value exists in another collection on the same request (Laravel <c>in_array</c>).</summary>
internal sealed class InCollectionValidator<T, TProperty>(
    Func<T, IEnumerable<TProperty>?> source,
    IEqualityComparer<TProperty>? comparer) : PropertyValidator<T, TProperty>
{
    private readonly IEqualityComparer<TProperty> effectiveComparer = comparer ?? EqualityComparer<TProperty>.Default;

    public override string Name => "InArrayValidator";

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        var allowed = source(context.InstanceToValidate);
        return allowed is not null && allowed.Contains(value, effectiveComparer);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

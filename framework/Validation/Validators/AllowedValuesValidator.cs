using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a non-null value is not in the allowed set.</summary>
internal sealed class AllowedValuesValidator<T, TProperty> : PropertyValidator<T, TProperty>, IAllowedValuesValidator
{
    private readonly HashSet<TProperty> allowed;
    private readonly IReadOnlyList<object?> values;

    public AllowedValuesValidator(IEnumerable<TProperty> allowed, IEqualityComparer<TProperty>? comparer)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        var list = allowed.ToList();
        this.allowed = new HashSet<TProperty>(list, comparer);
        values = list.Cast<object?>().ToArray();
    }

    public override string Name => "InValidator";

    public IReadOnlyList<object?> AllowedValues => values;

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || allowed.Contains(value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

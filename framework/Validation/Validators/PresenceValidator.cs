using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Evaluates Laravel-style presence, filled, missing, conditional requirement, and prohibition predicates.</summary>
internal sealed class PresenceValidator<T, TProperty>(
    string name,
    Func<T, TProperty, bool> predicate) : PropertyValidator<T, TProperty>
{
    public override string Name => name;

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return predicate(context.InstanceToValidate, value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

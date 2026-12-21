using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates Laravel-style accepted, declined, and boolean-like values.</summary>
internal sealed class AcceptanceValidator<T, TProperty>(
    string name,
    Func<object?, bool> predicate,
    bool skipNull) : PropertyValidator<T, TProperty>
{
    public override string Name => name;

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (skipNull && !PresenceState.IsPresent(value))
        {
            return true;
        }

        return predicate(value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

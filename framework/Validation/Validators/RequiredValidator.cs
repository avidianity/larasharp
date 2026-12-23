using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Laravel-style <c>required</c> validator treating <c>false</c> and <c>0</c> as filled while projecting OpenAPI <c>required</c>.</summary>
internal sealed class RequiredValidator<T, TProperty> : PropertyValidator<T, TProperty>, INotEmptyValidator
{
    public override string Name => "NotEmptyValidator";

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return PresenceState.IsFilled(value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

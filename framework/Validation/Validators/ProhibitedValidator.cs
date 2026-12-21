using FluentValidation;
using FluentValidation.Validators;
using System.Collections;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a prohibited field is present or non-empty.</summary>
internal sealed class ProhibitedValidator<T, TProperty> : PropertyValidator<T, TProperty>
{
    public override string Name => "ProhibitedValidator";

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        var type = value.GetType();
        if (PatchFieldType.IsPatchField(type))
        {
            return !(bool)type.GetProperty(nameof(PatchField<object>.IsSet))!.GetValue(value)!;
        }

        if (value is string text)
        {
            return text.Length == 0;
        }

        if (value is IEnumerable items)
        {
            foreach (var _ in items)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

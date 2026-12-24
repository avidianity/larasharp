using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a string is not a canonical 26-character Crockford Base32 ULID.</summary>
internal sealed class UlidValidator<T> : PropertyValidator<T, string?>
{
    public override string Name => "UlidValidator";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || Ulid.TryParse(value, out _);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

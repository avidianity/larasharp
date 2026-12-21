using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a string is not a canonical hyphenated UUID (36 characters).</summary>
internal sealed class UuidValidator<T> : PropertyValidator<T, string?>, IFormatValidator
{
    public override string Name => "UuidValidator";

    public string Format => "uuid";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || Guid.TryParseExact(value, "D", out _);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

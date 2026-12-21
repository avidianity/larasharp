using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a non-null string fails a named character-class or casing predicate.</summary>
internal sealed class StringPredicateValidator<T>(string name, Func<string, bool> predicate) : PropertyValidator<T, string?>
{
    public override string Name => name;

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null || predicate(value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Fails when a string is not a canonical hyphenated UUID (optionally enforcing RFC version 1-8).</summary>
internal sealed class UuidValidator<T> : PropertyValidator<T, string?>, IFormatValidator
{
    private readonly int? version;
    private readonly bool skipEmpty;

    public UuidValidator(int? version = null, bool skipEmpty = false)
    {
        if (version is < 1 or > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "UUID version must be between 1 and 8.");
        }

        this.version = version;
        this.skipEmpty = skipEmpty;
    }

    public override string Name => "UuidValidator";

    public string Format => "uuid";

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0))
        {
            return true;
        }

        if (!Guid.TryParseExact(value, "D", out _))
        {
            return false;
        }

        if (version is not { } expected)
        {
            return true;
        }

        var versionChar = (char)('0' + expected);
        var variantChar = char.ToLowerInvariant(value[19]);
        return value[14] == versionChar && variantChar is '8' or '9' or 'a' or 'b';
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

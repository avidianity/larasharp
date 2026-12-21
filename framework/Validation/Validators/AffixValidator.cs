using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates string prefix or suffix inclusion and exclusion rules.</summary>
internal sealed class AffixValidator<T> : PropertyValidator<T, string?>
{
    private readonly string[] values;
    private readonly string formattedList;
    private readonly bool prefix;
    private readonly bool negated;
    private readonly StringComparison comparison;

    public AffixValidator(IEnumerable<string> values, bool prefix, bool negated, StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentNullException.ThrowIfNull(values);
        this.values = values.Where(static item => !string.IsNullOrEmpty(item)).ToArray();
        if (this.values.Length == 0)
        {
            throw new ArgumentException("At least one non-empty value must be provided.", nameof(values));
        }

        formattedList = string.Join(", ", this.values);
        this.prefix = prefix;
        this.negated = negated;
        this.comparison = comparison;
    }

    public override string Name => (prefix, negated) switch
    {
        (true, false) => "StartsWithValidator",
        (true, true) => "DoesntStartWithValidator",
        (false, false) => "EndsWithValidator",
        (false, true) => "DoesntEndWithValidator",
    };

    public override bool IsValid(ValidationContext<T> context, string? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("Values", formattedList);
        var matched = prefix
            ? values.Any(item => value.StartsWith(item, comparison))
            : values.Any(item => value.EndsWith(item, comparison));
        return negated ? !matched : matched;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

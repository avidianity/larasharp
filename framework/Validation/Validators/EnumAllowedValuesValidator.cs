using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Snapshotted <see cref="EnumRuleBase"/> validator that projects allowed values into OpenAPI 3.1.</summary>
internal sealed class EnumAllowedValuesValidator<T, TProperty> : PropertyValidator<T, TProperty>, IAllowedValuesValidator
{
    private readonly Func<object?, bool> predicate;
    private readonly IReadOnlyList<object?> allowedValues;
    private readonly bool skipEmpty;

    public EnumAllowedValuesValidator(EnumRuleBase enumRule, bool skipEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(enumRule);
        predicate = enumRule.SnapshotPredicate();
        var target = Nullable.GetUnderlyingType(typeof(TProperty)) ?? typeof(TProperty);
        allowedValues = RulePattern.IsIntegerType(target)
            ? enumRule.GetAllowedNumericValues()
            : enumRule.GetAllowedNames().Cast<object?>().ToArray();
        this.skipEmpty = skipEmpty;
    }

    public override string Name => "EnumValidator";

    public IReadOnlyList<object?> AllowedValues => allowedValues;

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value is string s && s.Length == 0))
        {
            return true;
        }

        return predicate(value);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

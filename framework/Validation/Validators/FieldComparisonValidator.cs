using FluentValidation;
using FluentValidation.Validators;
using System.Linq.Expressions;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Compares a field against another property for Laravel <c>confirmed</c>, <c>same</c>, and <c>different</c> rules without leaking values.</summary>
internal sealed class FieldComparisonValidator<T, TProperty> : PropertyValidator<T, TProperty>
{
    private readonly string name;
    private readonly Func<T, TProperty> otherAccessor;
    private readonly string otherDisplayName;
    private readonly bool mustMatch;
    private readonly IEqualityComparer<TProperty> comparer;

    public FieldComparisonValidator(
        string name,
        Expression<Func<T, TProperty>> otherExpression,
        bool mustMatch,
        IEqualityComparer<TProperty>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(otherExpression);
        this.name = name;
        otherAccessor = otherExpression.Compile();
        var field = ValidationSetup.FieldName((otherExpression.Body as MemberExpression)?.Member, otherExpression);
        otherDisplayName = (field ?? "other").Replace('_', ' ');
        this.mustMatch = mustMatch;
        this.comparer = comparer ?? EqualityComparer<TProperty>.Default;
    }

    public override string Name => name;

    public override bool IsValid(ValidationContext<T> context, TProperty value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("OtherProperty", otherDisplayName);
        var equal = comparer.Equals(value, otherAccessor(context.InstanceToValidate));
        return mustMatch ? equal : !equal;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

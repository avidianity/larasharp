using FluentValidation;
using System.Linq.Expressions;

namespace Larasharp.Framework.Validation;

/// <summary>Helpers for declaring FluentValidation rules against <see cref="PatchField{T}"/> properties.</summary>
public static class PatchRules
{
    /// <summary>
    /// Declares rules on the unwrapped value of a <see cref="PatchField{T}"/> and automatically guards them with <see cref="PatchField{T}.IsSet"/>,
    /// safely short-circuiting when any nullable intermediate parent is <c>null</c>.
    /// </summary>
    public static void RuleForPatch<T, TValue>(
        this AbstractValidator<T> validator,
        Expression<Func<T, PatchField<TValue>>> expression,
        Action<IRuleBuilderInitial<T, TValue?>> configure)
    {
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(configure);

        var parameter = expression.Parameters[0];
        var valueExpression = Expression.Lambda<Func<T, TValue?>>(
            Expression.Property(expression.Body, nameof(PatchField<TValue>.Value)),
            parameter);
        var isSetExpression = BuildNullSafeIsSet(expression.Body);
        var isSet = Expression.Lambda<Func<T, bool>>(isSetExpression, parameter).Compile();

        validator.When(isSet, () => configure(validator.RuleFor(valueExpression)));
    }

    private static Expression BuildNullSafeIsSet(Expression target)
    {
        Expression guard = Expression.Property(target, nameof(PatchField<object>.IsSet));
        var current = (target as MemberExpression)?.Expression;
        while (current is MemberExpression parent)
        {
            if (CanBeNull(parent.Type))
            {
                guard = Expression.AndAlso(
                    Expression.NotEqual(parent, Expression.Constant(null, parent.Type)),
                    guard);
            }

            current = parent.Expression;
        }

        return guard;
    }

    private static bool CanBeNull(Type type) =>
        !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
}

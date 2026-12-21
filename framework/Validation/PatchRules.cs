using FluentValidation;
using System.Linq.Expressions;

namespace Larasharp.Framework.Validation;

/// <summary>Helpers for declaring FluentValidation rules against <see cref="PatchField{T}"/> properties.</summary>
public static class PatchRules
{
    /// <summary>
    /// Declares rules on the unwrapped value of a <see cref="PatchField{T}"/> and automatically guards them with <see cref="PatchField{T}.IsSet"/>.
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
        var isSet = Expression.Lambda<Func<T, bool>>(
            Expression.Property(expression.Body, nameof(PatchField<TValue>.IsSet)),
            parameter).Compile();

        validator.When(isSet, () => configure(validator.RuleFor(valueExpression)));
    }
}

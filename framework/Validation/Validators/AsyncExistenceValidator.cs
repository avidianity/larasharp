using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Async validator for existence and uniqueness checks with Laravel-style error messages.</summary>
internal sealed class AsyncExistenceValidator<T, TProperty>(
    string name,
    Func<T, TProperty, CancellationToken, Task<bool>> predicate) : AsyncPropertyValidator<T, TProperty>
{
    public override string Name => name;

    public override Task<bool> IsValidAsync(ValidationContext<T> context, TProperty value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        return value is null
            ? Task.FromResult(true)
            : predicate(context.InstanceToValidate, value, cancellation);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

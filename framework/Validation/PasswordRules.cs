using FluentValidation;
using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel-style password complexity and current-password verification rules.</summary>
public static class PasswordRules
{
    /// <summary>Validates password strength using <see cref="PasswordRule"/> (defaults to <see cref="PasswordRule.CreateDefault"/>).</summary>
    public static IRuleBuilderOptions<T, string?> Password<T>(
        this IRuleBuilder<T, string?> rule,
        Action<PasswordRule>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var policy = configure is null ? PasswordRule.CreateDefault() : new PasswordRule();
        configure?.Invoke(policy);
        var validator = new PasswordValidator<T>(policy);
        return rule.SetValidator(validator).Configure(validationRule => validator.AttachComponent(validationRule.Current));
    }

    /// <summary>Verifies that a non-null string matches the caller's current password via an async callback.</summary>
    public static IRuleBuilderOptions<T, string?> CurrentPasswordAsync<T>(
        this IRuleBuilder<T, string?> rule,
        Func<string, CancellationToken, Task<bool>> verify)
    {
        ArgumentNullException.ThrowIfNull(verify);
        return rule.CurrentPasswordAsync((_, value, ct) => verify(value, ct));
    }

    /// <summary>Verifies that a non-null string matches the caller's current password via an instance-aware async callback.</summary>
    public static IRuleBuilderOptions<T, string?> CurrentPasswordAsync<T>(
        this IRuleBuilder<T, string?> rule,
        Func<T, string, CancellationToken, Task<bool>> verify)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(verify);
        return rule.SetAsyncValidator(new AsyncExistenceValidator<T, string?>("CurrentPasswordValidator",
            (instance, value, ct) => verify(instance, value!, ct)));
    }
}

using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a field matches the authenticated user's current password via <see cref="ICurrentPasswordVerifier"/>.</summary>
internal sealed class CurrentPasswordRuleValidator<T, TProperty>(string? guard, bool skipEmpty)
    : AsyncPropertyValidator<T, TProperty>
{
    public override string Name => "CurrentPasswordValidator";

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, TProperty value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value is string { Length: 0 }))
        {
            return true;
        }

        if (value is not string password)
        {
            return false;
        }

        var verifier = ValidationSetup.ResolveService<ICurrentPasswordVerifier>(context.InstanceToValidate)
            ?? throw new InvalidOperationException(
                $"Validation rule 'current_password' requires an '{nameof(ICurrentPasswordVerifier)}' service to be registered.");

        return await verifier.VerifyAsync(password, guard, cancellation).ConfigureAwait(false);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

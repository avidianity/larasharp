using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a password has not appeared in breach datasets beyond a configured threshold.</summary>
internal sealed class PasswordUncompromisedValidator<T>(int threshold, bool skipEmpty)
    : AsyncPropertyValidator<T, string?>
{
    public override string Name => "PasswordUncompromisedValidator";

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, string? value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0) || ValidationSetup.HasFieldFailed(context, context.PropertyPath))
        {
            return true;
        }

        var checker = ValidationSetup.ResolveService<IPasswordBreachChecker>(context.InstanceToValidate)
            ?? throw new InvalidOperationException(
                $"Validation rule 'password.uncompromised' requires an '{nameof(IPasswordBreachChecker)}' service to be registered.");

        var count = await checker.CountBreachesAsync(value, cancellation).ConfigureAwait(false);
        return count <= threshold;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

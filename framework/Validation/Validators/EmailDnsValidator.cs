using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that an email address's domain resolves via <see cref="IDnsRecordChecker"/>.</summary>
internal sealed class EmailDnsValidator<T>(bool skipEmpty) : AsyncPropertyValidator<T, string?>
{
    public override string Name => "EmailValidator";

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, string? value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value.Length == 0)) return true;
        if (!EmailModeValidator<T>.TrySplitParts(value, out _, out var domain)) return false;

        var checker = ValidationSetup.ResolveService<IDnsRecordChecker>(context.InstanceToValidate)
            ?? throw new InvalidOperationException(
                $"Validation rule 'email:dns' requires an '{nameof(IDnsRecordChecker)}' service to be registered.");

        return await checker.HasValidMailHostAsync(domain, cancellation).ConfigureAwait(false);
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

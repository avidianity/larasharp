using FluentValidation;
using FluentValidation.Results;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Rules;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Adapts a <see cref="CustomRule"/> (<see cref="Contracts.ICustomRule"/> or callback) to FluentValidation.</summary>
internal sealed class CustomRuleValidator<T, TProperty>(CustomRule rule, bool skipNull) : AsyncPropertyValidator<T, TProperty>
{
    public override string Name => "CustomRuleValidator";

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, TProperty value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (skipNull && value is null)
        {
            return true;
        }

        var attribute = string.IsNullOrWhiteSpace(context.DisplayName) ? context.PropertyPath : context.DisplayName;
        var errors = new List<string>();
        await rule.EvaluateAsync(attribute, value, errors.Add, cancellation).ConfigureAwait(false);
        foreach (var error in errors)
        {
            context.AddFailure(new ValidationFailure(context.PropertyPath, error));
            ValidationSetup.MarkFieldFailed(context, context.PropertyPath);
        }

        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, "PredicateValidator");
}

using FluentValidation;

namespace Larasharp.Tests.Support.Http;

internal sealed class ChargeValidator : AbstractValidator<Charge>
{
    public ChargeValidator() => RuleFor(charge => charge.Amount).NotNull().InclusiveBetween(1, 1000);
}

using FluentValidation;

namespace Larasharp.Tests.Support.Bootstrap;

internal sealed class CreateJourneyOrderValidator : AbstractValidator<CreateJourneyOrderRequest>
{
    public CreateJourneyOrderValidator()
    {
        RuleFor(x => x.Reference).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Quantity).GreaterThan(0).LessThanOrEqualTo(1000);
        RuleFor(x => x.CustomerEmail).NotEmpty().EmailAddress();
    }
}

using FluentValidation;

namespace Larasharp.Tests.Support.Http;

internal sealed class WidgetPartValidator : AbstractValidator<WidgetPart>
{
    public WidgetPartValidator()
    {
        RuleFor(part => part.Sku).NotEmpty().MaximumLength(20);
        RuleFor(part => part.Count).NotNull().InclusiveBetween(1, 99);
    }
}

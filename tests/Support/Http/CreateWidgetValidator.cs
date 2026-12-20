using Larasharp.Framework.Validation;
using FluentValidation;

namespace Larasharp.Tests.Support.Http;

internal sealed class CreateWidgetValidator : AbstractValidator<CreateWidget>
{
    public CreateWidgetValidator()
    {
        RuleFor(widget => widget.Name).NotEmpty().MaximumLength(50);
        RuleFor(widget => widget.Quantity).NotNull().InclusiveBetween(1, 1000);
        RuleFor(widget => widget.Tags).MaxItems(5);
        RuleForEach(widget => widget.Tags).NotEmpty().MaximumLength(20);
        RuleFor(widget => widget.Parts).MaxItems(10);
        RuleForEach(widget => widget.Parts).NotNull().SetValidator(new WidgetPartValidator());
        RuleFor(widget => widget.Code).Matches("^[A-Z]{3}$").MaximumLength(3);
        RuleFor(widget => widget.Notes).MaximumLength(200);
        RuleFor(widget => widget.Notes).NotEmpty().When(widget => widget.Quantity > 100);
    }
}

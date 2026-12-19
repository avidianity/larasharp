using FluentValidation;

namespace Larasharp.Tests.Support.Http;

internal sealed class UpdateWidgetValidator : AbstractValidator<UpdateWidget>
{
    public UpdateWidgetValidator()
    {
        RuleFor(widget => widget.Name.Value).NotEmpty().MaximumLength(50).When(widget => widget.Name.IsSet);
        RuleFor(widget => widget.Notes.Value).MaximumLength(200).When(widget => widget.Notes.IsSet);
        RuleFor(widget => widget.Quantity.Value).InclusiveBetween(1, 1000).When(widget => widget.Quantity.IsSet);
    }
}

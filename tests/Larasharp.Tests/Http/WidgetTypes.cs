using FluentValidation;
using Larasharp.Host.Http;

namespace Larasharp.Tests.Http;

/// <summary>A synthetic record used only by the test host.</summary>
internal sealed record Widget(long Id, string Name, int Quantity, string? Notes, IReadOnlyList<string> Tags);

/// <summary>The create input, with nested parts, a pattern, a date and a conditional field.</summary>
internal sealed record CreateWidget(
    string? Name,
    int? Quantity,
    IReadOnlyList<string>? Tags,
    IReadOnlyList<WidgetPart>? Parts,
    DateOnly? AvailableOn,
    string? Code,
    string? Notes);

internal sealed record WidgetPart(string? Sku, int? Count);

/// <summary>The PATCH input: absent fields stay, <c>null</c> clears, values replace.</summary>
internal sealed record UpdateWidget(Optional<string> Name, Optional<string?> Notes, Optional<int> Quantity);

internal sealed record Charge(int? Amount);

internal sealed class CreateWidgetValidator : AbstractValidator<CreateWidget>
{
    public CreateWidgetValidator()
    {
        RuleFor(widget => widget.Name).NotEmpty().MaximumLength(50);
        RuleFor(widget => widget.Quantity).NotNull().InclusiveBetween(1, 1000);
        RuleFor(widget => widget.Tags).MaxItems(5);
        RuleForEach(widget => widget.Tags).NotEmpty().MaximumLength(20);
        RuleFor(widget => widget.Parts).MaxItems(10);
        RuleForEach(widget => widget.Parts).SetValidator(new WidgetPartValidator());
        RuleFor(widget => widget.Code).Matches("^[A-Z]{3}$").MaximumLength(3);
        RuleFor(widget => widget.Notes).MaximumLength(200);
        RuleFor(widget => widget.Notes).NotEmpty().When(widget => widget.Quantity > 100);
    }
}

internal sealed class WidgetPartValidator : AbstractValidator<WidgetPart>
{
    public WidgetPartValidator()
    {
        RuleFor(part => part.Sku).NotEmpty().MaximumLength(20);
        RuleFor(part => part.Count).NotNull().InclusiveBetween(1, 99);
    }
}

internal sealed class UpdateWidgetValidator : AbstractValidator<UpdateWidget>
{
    public UpdateWidgetValidator()
    {
        RuleFor(widget => widget.Name.Value).NotEmpty().MaximumLength(50).When(widget => widget.Name.IsSet);
        RuleFor(widget => widget.Notes.Value).MaximumLength(200).When(widget => widget.Notes.IsSet);
        RuleFor(widget => widget.Quantity.Value).InclusiveBetween(1, 1000).When(widget => widget.Quantity.IsSet);
    }
}

internal sealed class ChargeValidator : AbstractValidator<Charge>
{
    public ChargeValidator() => RuleFor(charge => charge.Amount).NotNull().InclusiveBetween(1, 1000);
}

using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>A collection rule that the contract reports as <c>minItems</c>.</summary>
internal interface IMinItemsValidator : IPropertyValidator
{
    int Min { get; }
}

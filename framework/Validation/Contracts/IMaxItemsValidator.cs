using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>A collection rule that the contract reports as <c>maxItems</c>.</summary>
internal interface IMaxItemsValidator : IPropertyValidator
{
    int Max { get; }
}

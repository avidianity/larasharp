using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>A membership rule that the contract reports as an OpenAPI <c>enum</c>.</summary>
internal interface IAllowedValuesValidator : IPropertyValidator
{
    IReadOnlyList<object?> AllowedValues { get; }
}

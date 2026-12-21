using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>A numeric divisibility rule projected to OpenAPI <c>multipleOf</c>.</summary>
internal interface IMultipleOfValidator : IPropertyValidator
{
    decimal Factor { get; }
}

using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>A string format rule that the contract reports as an OpenAPI <c>format</c>.</summary>
internal interface IFormatValidator : IPropertyValidator
{
    string Format { get; }
}

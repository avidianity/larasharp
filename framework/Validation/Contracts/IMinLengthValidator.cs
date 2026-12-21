using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>A string rule that enforces a minimum character length for OpenAPI <c>minLength</c>.</summary>
internal interface IMinLengthValidator : IPropertyValidator
{
    int MinLength { get; }
}

using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>A collection rule that the contract reports as <c>uniqueItems: true</c>.</summary>
internal interface IUniqueItemsValidator : IPropertyValidator;

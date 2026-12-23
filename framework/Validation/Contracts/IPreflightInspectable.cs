using FluentValidation;

namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Exposes nested validators or dynamic rule descriptors for preflight checks and OpenAPI projection.</summary>
internal interface IPreflightInspectable
{
    bool AppliesUnconditionallyToItems => false;

    IEnumerable<IValidator> GetNestedValidators() => [];

    IEnumerable<object> GetNestedDescriptors() => [];
}

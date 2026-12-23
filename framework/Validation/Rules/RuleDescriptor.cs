using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Rules;

/// <summary>Base descriptor for all structured validation rules.</summary>
public abstract class RuleDescriptor(string name) : IRule
{
    /// <inheritdoc />
    public string Name { get; } = string.IsNullOrWhiteSpace(name)
        ? throw new ArgumentException("Rule name must not be empty.", nameof(name))
        : name;
}

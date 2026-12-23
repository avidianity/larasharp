namespace Larasharp.Framework.Validation.Rules;

/// <summary>Structured rule with a canonical name and ordered arguments.</summary>
public sealed class NamedRule(string name, params object?[] arguments) : RuleDescriptor(name)
{
    /// <summary>Structured arguments supplied to the rule.</summary>
    public IReadOnlyList<object?> Arguments { get; } = arguments ?? [];
}

namespace Larasharp.Framework.Validation.Rules;

/// <summary>Conditional rule group that selects <see cref="ThenRules"/> or <see cref="OtherwiseRules"/>.</summary>
public sealed class WhenRule : RuleDescriptor
{
    public WhenRule(
        Func<bool> condition,
        IReadOnlyList<RuleDescriptor> thenRules,
        IReadOnlyList<RuleDescriptor>? otherwiseRules = null,
        bool? staticCondition = null)
        : base("when")
    {
        Condition = condition ?? throw new ArgumentNullException(nameof(condition));
        ThenRules = thenRules ?? throw new ArgumentNullException(nameof(thenRules));
        OtherwiseRules = otherwiseRules ?? [];
        StaticCondition = staticCondition;
    }

    /// <summary>Predicate determining which branch applies.</summary>
    public Func<bool> Condition { get; }

    /// <summary>Constant boolean value when created from <c>Rule.When(bool, ...)</c>, or null for dynamic predicates.</summary>
    internal bool? StaticCondition { get; }

    /// <summary>Rules applied when <see cref="Condition"/> returns true.</summary>
    public IReadOnlyList<RuleDescriptor> ThenRules { get; }

    /// <summary>Rules applied when <see cref="Condition"/> returns false.</summary>
    public IReadOnlyList<RuleDescriptor> OtherwiseRules { get; }
}

namespace Larasharp.Framework.Validation.Rules;

/// <summary>Applies <see cref="ItemRules"/> to every element of an enumerable field.</summary>
public sealed class ForEachRule : RuleDescriptor
{
    public ForEachRule(IReadOnlyList<RuleDescriptor> itemRules)
        : base("for_each")
    {
        ItemRules = itemRules ?? throw new ArgumentNullException(nameof(itemRules));
    }

    /// <summary>Rules applied to each element of the collection.</summary>
    public IReadOnlyList<RuleDescriptor> ItemRules { get; }
}

namespace Larasharp.Framework.Validation.Rules;

/// <summary>Disjunctive rule group that passes when at least one branch passes.</summary>
public sealed class AnyOfRule : RuleDescriptor
{
    public AnyOfRule(IReadOnlyList<IReadOnlyList<RuleDescriptor>> branches)
        : base("any_of")
    {
        ArgumentNullException.ThrowIfNull(branches);
        if (branches.Count == 0)
        {
            throw new ArgumentException("At least one branch is required for Rule.AnyOf.", nameof(branches));
        }

        Branches = branches;
    }

    /// <summary>Candidate rule branches; the field is valid if any branch passes.</summary>
    public IReadOnlyList<IReadOnlyList<RuleDescriptor>> Branches { get; }
}

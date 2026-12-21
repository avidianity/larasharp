using FluentValidation;
using FluentValidation.Validators;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a collection contains all required values or excludes all forbidden values.</summary>
internal sealed class CollectionContainsValidator<T, TCollection, TItem> : PropertyValidator<T, TCollection>
    where TCollection : IEnumerable<TItem>?
{
    private readonly TItem[] targets;
    private readonly IEqualityComparer<TItem> comparer;
    private readonly bool negated;

    public CollectionContainsValidator(IEnumerable<TItem> targets, bool negated, IEqualityComparer<TItem>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        this.targets = targets.ToArray();
        if (this.targets.Length == 0)
        {
            throw new ArgumentException("At least one target item must be provided.", nameof(targets));
        }

        this.negated = negated;
        this.comparer = comparer ?? EqualityComparer<TItem>.Default;
    }

    public override string Name => negated ? "DoesntContainValidator" : "ContainsValidator";

    public override bool IsValid(ValidationContext<T> context, TCollection value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        var set = new HashSet<TItem>(value, comparer);
        return negated
            ? targets.All(target => !set.Contains(target))
            : targets.All(target => set.Contains(target));
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);
}

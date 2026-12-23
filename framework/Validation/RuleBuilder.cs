using System.Linq.Expressions;

namespace Larasharp.Framework.Validation;

/// <summary>Fluent rule declaration builder used inside <see cref="Validator{T}.Rules"/>.</summary>
public sealed class RuleBuilder<T>
    where T : notnull
{
    internal List<Action<CompiledValidator<T>>> Registrations { get; } = [];

    /// <summary>Declares validation rules for a property on <typeparamref name="T"/>.</summary>
    public RuleBuilder<T> Field<TProperty>(Expression<Func<T, TProperty>> property, RuleSpec rules)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(rules);
        Registrations.Add(validator => validator.AddFieldRule(property, rules));
        return this;
    }

    /// <summary>Declares validation rules applied to every element of a collection property.</summary>
    public RuleBuilder<T> Each<TItem>(Expression<Func<T, IEnumerable<TItem>?>> collection, RuleSpec rules)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(rules);
        Registrations.Add(validator => validator.AddEachRule(collection, rules));
        return this;
    }

    /// <summary>Declares nested object validation rules for every element of a collection property.</summary>
    public RuleBuilder<T> Each<TItem>(
        Expression<Func<T, IEnumerable<TItem>?>> collection,
        Action<ItemRuleBuilder<T, TItem>> configure)
        where TItem : notnull
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(configure);
        Registrations.Add(validator => validator.AddEachObjectRule(collection, configure));
        return this;
    }

    /// <summary>Declares validation rules on the unwrapped value of a <see cref="PatchField{TProperty}"/> guarded by presence.</summary>
    public RuleBuilder<T> Patch<TProperty>(Expression<Func<T, PatchField<TProperty>>> property, RuleSpec rules)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(rules);
        Registrations.Add(validator => validator.AddPatchRule(property, rules));
        return this;
    }

    /// <summary>Conditionally applies rules evaluated per validation run against <typeparamref name="T"/>.</summary>
    public RuleBuilder<T> When(
        Func<T, bool> condition,
        Action<RuleBuilder<T>> configure,
        Action<RuleBuilder<T>>? otherwise = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(configure);
        Registrations.Add(validator => validator.AddConditional(condition, configure, otherwise));
        return this;
    }
}

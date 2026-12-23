using System.Linq.Expressions;

namespace Larasharp.Framework.Validation;

/// <summary>Fluent rule declaration builder for elements inside <see cref="RuleBuilder{T}.Each{TItem}(Expression{Func{T, IEnumerable{TItem}?}}, Action{ItemRuleBuilder{T, TItem}})"/>.</summary>
public sealed class ItemRuleBuilder<T, TItem>
    where T : notnull
    where TItem : notnull
{
    private readonly RuleBuilder<TItem> inner;

    internal ItemRuleBuilder(RuleBuilder<TItem> inner)
    {
        this.inner = inner;
    }

    /// <summary>Declares validation rules for a property on each <typeparamref name="TItem"/>.</summary>
    public ItemRuleBuilder<T, TItem> Field<TProperty>(Expression<Func<TItem, TProperty>> property, RuleSpec rules)
    {
        inner.Field(property, rules);
        return this;
    }

    /// <summary>Declares validation rules for a nested collection property on each <typeparamref name="TItem"/>.</summary>
    public ItemRuleBuilder<T, TItem> Each<TNested>(Expression<Func<TItem, IEnumerable<TNested>?>> collection, RuleSpec rules)
    {
        inner.Each(collection, rules);
        return this;
    }

    /// <summary>Declares validation rules for a <see cref="PatchField{TProperty}"/> property on each <typeparamref name="TItem"/>.</summary>
    public ItemRuleBuilder<T, TItem> Patch<TProperty>(Expression<Func<TItem, PatchField<TProperty>>> property, RuleSpec rules)
    {
        inner.Patch(property, rules);
        return this;
    }
}

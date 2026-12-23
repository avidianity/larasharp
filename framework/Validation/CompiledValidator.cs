using FluentValidation;
using Larasharp.Framework.Validation.Validators;
using System.Linq.Expressions;

namespace Larasharp.Framework.Validation;

/// <summary>Internal FluentValidation validator compiled from a <see cref="RuleBuilder{T}"/> definition.</summary>
internal sealed class CompiledValidator<T> : AbstractValidator<T>
    where T : notnull
{
    private readonly IReadOnlyDictionary<string, string> messages;
    private readonly IReadOnlyDictionary<string, string> attributes;
    private readonly string? keyPrefix;

    public CompiledValidator(
        RuleBuilder<T> builder,
        bool stopOnFirstFailure,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        string? keyPrefix = null)
    {
        this.messages = messages;
        this.attributes = attributes;
        this.keyPrefix = keyPrefix;
        if (stopOnFirstFailure)
        {
            ClassLevelCascadeMode = CascadeMode.Stop;
            RuleLevelCascadeMode = CascadeMode.Stop;
        }

        foreach (var compile in builder.Registrations)
        {
            compile(this);
        }
    }

    public void AddFieldRule<TProperty>(Expression<Func<T, TProperty>> property, RuleSpec spec)
    {
        var fieldKey = ValidationSetup.FieldName(null, property) ?? string.Empty;
        var prefixed = keyPrefix is null ? null : $"{keyPrefix}.{fieldKey}";
        var getter = PropertyGetterCache.GetOrCompile(property);
        ApplyWithOptionalDynamicBail(spec, forceBail => RuleCompiler.Apply(
            RuleFor(property),
            spec.Rules,
            fieldKey,
            messages,
            attributes,
            (model, _) => getter(model),
            typeof(T),
            prefixed,
            forceBail: forceBail,
            stopOnFirstFailure: ClassLevelCascadeMode == CascadeMode.Stop));
    }

    public void AddEachRule<TItem>(Expression<Func<T, IEnumerable<TItem>?>> collection, RuleSpec spec)
    {
        var fieldKey = ValidationSetup.FieldName(null, collection) ?? string.Empty;
        var wildcard = $"{fieldKey}.*";
        var prefixed = keyPrefix is null ? null : $"{keyPrefix}.{wildcard}";
        RuleForEach(collection).SetAsyncValidator(new CollectionItemRuleValidator<T, TItem>(
            spec,
            wildcard,
            prefixed,
            messages,
            attributes,
            ClassLevelCascadeMode == CascadeMode.Stop));
    }

    public void AddEachObjectRule<TItem>(
        Expression<Func<T, IEnumerable<TItem>?>> collection,
        Action<ItemRuleBuilder<T, TItem>> configure)
        where TItem : notnull
    {
        var fieldKey = ValidationSetup.FieldName(null, collection) ?? string.Empty;
        var childPrefix = keyPrefix is null ? $"{fieldKey}.*" : $"{keyPrefix}.{fieldKey}.*";
        var itemBuilder = new RuleBuilder<TItem>();
        configure(new ItemRuleBuilder<T, TItem>(itemBuilder));
        var child = new CompiledValidator<TItem>(
            itemBuilder,
            ClassLevelCascadeMode == CascadeMode.Stop,
            messages,
            attributes,
            childPrefix);
        RuleForEach(collection).SetValidator(child);
    }

    public void AddPatchRule<TProperty>(Expression<Func<T, PatchField<TProperty>>> property, RuleSpec spec)
    {
        var fieldKey = ValidationSetup.FieldName(null, property) ?? string.Empty;
        var prefixed = keyPrefix is null ? null : $"{keyPrefix}.{fieldKey}";
        var patchGetter = PropertyGetterCache.GetOrCompile(property);
        ApplyWithOptionalDynamicBail(spec, forceBail => this.RuleForPatch(property, rule => RuleCompiler.Apply(
            rule,
            spec.Rules,
            fieldKey,
            messages,
            attributes,
            (model, _) => patchGetter(model).Value,
            typeof(T),
            prefixed,
            forceBail: forceBail,
            stopOnFirstFailure: ClassLevelCascadeMode == CascadeMode.Stop)));
    }

    public void AddConditional(
        Func<T, bool> condition,
        Action<RuleBuilder<T>> configure,
        Action<RuleBuilder<T>>? otherwise)
    {
        var thenBuilder = new RuleBuilder<T>();
        configure(thenBuilder);
        When(condition, () =>
        {
            foreach (var compile in thenBuilder.Registrations)
            {
                compile(this);
            }
        });

        if (otherwise is not null)
        {
            var elseBuilder = new RuleBuilder<T>();
            otherwise(elseBuilder);
            Unless(condition, () =>
            {
                foreach (var compile in elseBuilder.Registrations)
                {
                    compile(this);
                }
            });
        }
    }

    private void ApplyWithOptionalDynamicBail(RuleSpec spec, Action<bool> apply)
    {
        if (RuleCompiler.TryGetDynamicBail<T>(spec.Rules, out var bailActive))
        {
            var cachedBail = RuleCompiler.MemoizePerRun(bailActive);
            When(cachedBail, () => apply(true));
            Unless(cachedBail, () => apply(false));
            return;
        }

        apply(false);
    }
}

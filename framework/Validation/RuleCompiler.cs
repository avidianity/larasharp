using FluentValidation;
using Larasharp.Framework.Validation.Rules;
using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Compiles structured <see cref="RuleDescriptor"/> lists onto FluentValidation rule builders.</summary>
internal static class RuleCompiler
{
    private static readonly HashSet<string> ModifierNames = new(
        ["bail", "nullable", "sometimes", "exclude", "exclude_if", "exclude_unless", "exclude_with", "exclude_without"],
        StringComparer.Ordinal);

    private static readonly HashSet<string> ImplicitRuleNames = new(
        [
            "required", "required_if", "required_unless", "required_with", "required_with_all",
            "required_without", "required_without_all", "required_if_accepted", "required_if_declined",
            "required_array_keys", "present", "present_if", "present_unless", "present_with", "present_with_all",
            "missing", "missing_if", "missing_unless", "missing_with", "missing_with_all",
            "prohibited", "prohibited_if", "prohibited_unless", "prohibited_if_accepted", "prohibited_if_declined",
            "prohibits", "accepted", "accepted_if", "declined", "declined_if", "filled",
        ],
        StringComparer.Ordinal);

    private static readonly HashSet<string> SelfSkipEmptyRules = new(
        ["email", "url", "uuid", "ip", "ipv4", "ipv6", "regex", "not_regex", "date_format", "enum",
         "in", "not_in", "same", "different", "confirmed", "gt", "gte", "lt", "lte", "in_array",
         "after", "after_or_equal", "before", "before_or_equal", "date_equals", "max", "string"],
        StringComparer.Ordinal);

    public static void Apply<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        IReadOnlyList<RuleDescriptor> descriptors,
        string fieldKey,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        Func<T, ValidationContext<T>, TProperty>? valueGetter = null,
        Type? modelType = null,
        string? prefixedFieldKey = null,
        bool treatAsNumericOverride = false,
        bool forceBail = false,
        bool stopOnFirstFailure = false)
    {
        RuleArgumentValidator.ValidateDescriptors(descriptors, prefixedFieldKey ?? fieldKey, modelType, propertyType: typeof(TProperty));

        var entries = FlattenWithConditions<T>(descriptors, condition: null);
        var hasUnconditionalNullable = HasUnconditional(entries, "nullable");
        var hasUnconditionalSometimes = HasUnconditional(entries, "sometimes");
        var hasUnconditionalRequired = HasUnconditional(entries, "required");
        var treatAsNumeric = treatAsNumericOverride || HasUnconditionalNumeric(entries);
        var hasUnconditionalUlid = HasUnconditional(entries, "ulid");
        var customName = RuleMessageFormatter.ResolveAttribute(attributes, fieldKey, prefixedFieldKey);

        if (forceBail || HasUnconditional(entries, "bail"))
        {
            ApplyCascadeStop(rule);
        }

        var ctx = new CompileContext<T, TProperty>(
            fieldKey, prefixedFieldKey, modelType, hasUnconditionalNullable, hasUnconditionalSometimes,
            BuildModifierPredicate(entries, "sometimes"),
            BuildModifierPredicate(entries, "nullable"),
            hasUnconditionalRequired,
            BuildModifierPredicate(entries, "required"),
            treatAsNumeric,
            hasUnconditionalUlid,
            stopOnFirstFailure,
            messages, attributes, customName, valueGetter,
            BuildExcludeGuard(entries));

        foreach (var entry in entries)
        {
            if (!IsModifier(entry.Descriptor)) ApplyOne(rule, entry, ctx);
        }
    }

    internal static bool TryGetDynamicBail<T>(IReadOnlyList<RuleDescriptor> descriptors, out Func<T, bool> bailActive)
    {
        var entries = FlattenWithConditions<T>(descriptors, condition: null);
        if (HasUnconditional(entries, "bail"))
        {
            bailActive = static _ => true;
            return false;
        }

        var predicate = BuildModifierPredicate(entries, "bail");
        if (predicate is null)
        {
            bailActive = static _ => false;
            return false;
        }

        bailActive = predicate;
        return true;
    }

    internal static Func<T, ValidationContext<T>, bool> MemoizePerRun<T>(Func<T, bool> predicate)
    {
        var key = $"__larasharp_bail_{Guid.NewGuid():N}";
        return (model, ctx) =>
            ctx.RootContextData.TryGetValue(key, out var cached)
                ? (bool)cached
                : (bool)(ctx.RootContextData[key] = predicate(model));
    }

    internal static List<RuleDescriptor> Expand(IReadOnlyList<RuleDescriptor> descriptors)
    {
        var result = new List<RuleDescriptor>(descriptors.Count);
        foreach (var descriptor in descriptors)
        {
            if (descriptor is WhenRule when)
            {
                result.AddRange(Expand(when.Condition() ? when.ThenRules : when.OtherwiseRules));
            }
            else
            {
                result.Add(descriptor);
            }
        }

        return result;
    }

    internal static bool HasModifier(IReadOnlyList<RuleDescriptor> descriptors, string name) =>
        descriptors.Any(d => d is NamedRule && d.Name.Equals(name, StringComparison.Ordinal));

    internal static bool IsModifier(RuleDescriptor descriptor) =>
        descriptor is NamedRule && ModifierNames.Contains(descriptor.Name);

    internal static bool IsImplicit(string ruleName) => ImplicitRuleNames.Contains(ruleName);

    internal static bool MatchesExclusion(NamedRule named, object? instance)
    {
        var target = named.Arguments.Count > 0 ? named.Arguments[0]?.ToString() ?? string.Empty : string.Empty;
        var expected = named.Arguments.Skip(1).ToArray();
        return named.Name switch
        {
            "exclude" => true,
            "exclude_if" => FieldAccessor.MatchesAnyValue(FieldAccessor.GetValue(instance, target), expected),
            "exclude_unless" => !FieldAccessor.MatchesAnyValue(FieldAccessor.GetValue(instance, target), expected),
            "exclude_with" => PresenceState.IsFilled(FieldAccessor.GetValue(instance, target)),
            "exclude_without" => !PresenceState.IsFilled(FieldAccessor.GetValue(instance, target)),
            _ => false,
        };
    }

    private static List<ConditionalDescriptor<T>> FlattenWithConditions<T>(
        IReadOnlyList<RuleDescriptor> descriptors,
        Func<T, bool>? condition,
        bool branchNumeric = false,
        bool branchUlid = false)
    {
        var hasNumericHere = branchNumeric || descriptors.Any(static d => d is NamedRule { Name: "numeric" or "integer" });
        var hasUlidHere = branchUlid || descriptors.Any(static d => d is NamedRule { Name: "ulid" });
        var list = new List<ConditionalDescriptor<T>>(descriptors.Count);
        foreach (var descriptor in descriptors)
        {
            if (descriptor is WhenRule when) FlattenWhen(when, condition, hasNumericHere, hasUlidHere, list);
            else list.Add(new ConditionalDescriptor<T>(descriptor, condition, hasNumericHere, hasUlidHere));
        }
        return list;
    }

    private static void FlattenWhen<T>(
        WhenRule when,
        Func<T, bool>? condition,
        bool branchNumeric,
        bool branchUlid,
        List<ConditionalDescriptor<T>> target)
    {
        if (when.StaticCondition is { } staticResult)
        {
            var chosen = staticResult ? when.ThenRules : when.OtherwiseRules;
            target.AddRange(FlattenWithConditions(chosen, condition, branchNumeric, branchUlid));
            return;
        }

        var cond = when.Condition;
        target.AddRange(FlattenWithConditions(when.ThenRules, Combine(condition, _ => cond()), branchNumeric, branchUlid));
        target.AddRange(FlattenWithConditions(when.OtherwiseRules, Combine(condition, _ => !cond()), branchNumeric, branchUlid));
    }

    private static bool HasUnconditional<T>(List<ConditionalDescriptor<T>> entries, string name) =>
        entries.Any(e => e.Condition is null && e.Descriptor is NamedRule && e.Descriptor.Name.Equals(name, StringComparison.Ordinal));

    private static bool HasUnconditionalNumeric<T>(List<ConditionalDescriptor<T>> entries) =>
        entries.Any(static e => e.Condition is null && e.Descriptor is NamedRule { Name: "numeric" or "integer" });

    private static Func<T, bool>? BuildModifierPredicate<T>(List<ConditionalDescriptor<T>> entries, string name)
    {
        var matches = entries
            .Where(e => e.Descriptor is NamedRule && e.Descriptor.Name.Equals(name, StringComparison.Ordinal))
            .ToList();
        if (matches.Count == 0) return null;
        if (matches.Any(static e => e.Condition is null)) return static _ => true;
        return model => matches.Any(e => e.Condition!(model));
    }

    private static Func<T, bool>? BuildExcludeGuard<T>(List<ConditionalDescriptor<T>> entries)
    {
        var exclusions = entries
            .Where(static e => e.Descriptor is NamedRule n && n.Name.StartsWith("exclude", StringComparison.Ordinal))
            .ToList();
        if (exclusions.Count == 0) return null;

        return model => !exclusions.Any(e =>
            (e.Condition is null || e.Condition(model))
            && MatchesExclusion((NamedRule)e.Descriptor, model));
    }

    private static void ApplyOne<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        ConditionalDescriptor<T> entry,
        CompileContext<T, TProperty> ctx)
    {
        var descriptor = entry.Descriptor;
        var skipEmpty = !ctx.HasUnconditionalRequired && !IsImplicit(descriptor.Name);
        var treatAsNumeric = ctx.TreatAsNumeric || entry.BranchNumeric;
        var normalizeUlid = ctx.HasUnconditionalUlid || entry.BranchUlid;
        var emitted = Dispatch(rule, descriptor, ctx, treatAsNumeric, normalizeUlid, skipEmpty);
        if (emitted is null || emitted.Count == 0)
            throw new InvalidOperationException($"Unknown validation rule '{descriptor.Name}' on field '{ctx.PrefixedFieldKey ?? ctx.FieldKey}'.");

        foreach (var (builder, ruleName) in emitted)
        {
            Decorate(builder, ruleName, descriptor, entry.Condition, ctx, skipEmpty);
        }
    }

    private static List<(IRuleBuilderOptions<T, TProperty> Builder, string RuleName)>? Dispatch<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        RuleDescriptor descriptor,
        CompileContext<T, TProperty> ctx,
        bool treatAsNumeric,
        bool normalizeUlid,
        bool skipEmpty)
    {
        if (descriptor is CustomRule custom)
            return [(rule.SetAsyncValidator(new CustomRuleValidator<T, TProperty>(custom, ctx.HasUnconditionalNullable || ctx.HasUnconditionalSometimes)), "custom")];

        if (descriptor is NamedRule named)
        {
            if (named.Name is "exists" or "unique")
                return [(StructuredRuleCompiler.ApplyDatabaseNamed(rule, named, ctx.FieldKey, expectExists: named.Name == "exists", skipEmpty, normalizeUlid), named.Name)];
            if (PresenceRuleCompiler.TryApply(rule, named) is { } presence) return [(presence, named.Name)];
            if (BoundRuleCompiler.TryApply(rule, named, ctx.FieldKey, ctx.Attributes, treatAsNumeric, skipEmpty) is { } bound) return [(bound, named.Name)];
            return FormatRuleCompiler.TryApply(rule, named, ctx.FieldKey, ctx.Attributes, skipEmpty);
        }

        return StructuredRuleCompiler.TryApply(rule, descriptor, ctx.FieldKey, ctx.Messages, ctx.Attributes, skipEmpty, ctx.ModelType, ctx.StopOnFirstFailure, normalizeUlid);
    }

    private static void Decorate<T, TProperty>(
        IRuleBuilderOptions<T, TProperty> applied,
        string ruleName,
        RuleDescriptor descriptor,
        Func<T, bool>? branchCondition,
        CompileContext<T, TProperty> ctx,
        bool skipEmpty)
    {
        if (ctx.CustomName is not null) applied.WithName(ctx.CustomName);
        if (RuleMessageFormatter.Resolve(ctx.Messages, ctx.Attributes, ctx.FieldKey, ctx.PrefixedFieldKey, ruleName, descriptor) is { } message)
            applied.WithMessage(message);

        applied.WithState(static (_, _, vctx) => { ValidationSetup.MarkFieldFailed(vctx, vctx.PropertyPath); return null!; });

        var guard = BuildGuard(ruleName, branchCondition, ctx, skipEmpty);
        if (guard is not null) applied.When(guard, ApplyConditionTo.CurrentValidator);
    }

    private static Func<T, ValidationContext<T>, bool>? BuildGuard<T, TProperty>(
        string ruleName,
        Func<T, bool>? branchCondition,
        CompileContext<T, TProperty> ctx,
        bool skipEmpty)
    {
        var modelGuard = Combine(branchCondition, ctx.ExcludeGuard);
        Func<T, ValidationContext<T>, bool>? guard = modelGuard is null ? null : (model, _) => modelGuard(model);
        if (ctx.SometimesActive is { } sometimesActive && ctx.ValueGetter is { } sometimesGetter)
            guard = CombineCtx(guard, (model, vctx) => !sometimesActive(model) || PresenceState.IsPresent(sometimesGetter(model, vctx)));

        if (ruleName == "custom" && !ctx.HasUnconditionalNullable && ctx.NullableActive is { } nullableActive && ctx.ValueGetter is { } nullGetter)
            guard = CombineCtx(guard, (model, vctx) => !nullableActive(model) || nullGetter(model, vctx) is not null);

        if (NeedsEmptyStringGuard<TProperty>(ruleName, skipEmpty) && ctx.ValueGetter is { } emptyGetter)
        {
            var reqActive = ctx.RequiredActive;
            guard = CombineCtx(guard, (model, vctx) => (reqActive is not null && reqActive(model)) || emptyGetter(model, vctx) is not string text || text.Length > 0);
        }

        return guard;
    }

    private static void ApplyCascadeStop<T, TProperty>(IRuleBuilder<T, TProperty> rule)
    {
        if (rule is IRuleBuilderInitial<T, TProperty> initial)
        {
            initial.Cascade(CascadeMode.Stop);
        }
        else if (rule is IRuleBuilderInitialCollection<T, TProperty> collection)
        {
            collection.Cascade(CascadeMode.Stop);
        }
    }

    private static bool NeedsEmptyStringGuard<TProperty>(string ruleName, bool skipEmpty) =>
        skipEmpty && typeof(TProperty) == typeof(string) && !SelfSkipEmptyRules.Contains(ruleName);

    private static Func<T, bool>? Combine<T>(Func<T, bool>? first, Func<T, bool>? second) =>
        first is null ? second
        : second is null ? first
        : model => first(model) && second(model);

    private static Func<T, ValidationContext<T>, bool>? CombineCtx<T>(
        Func<T, ValidationContext<T>, bool>? first,
        Func<T, ValidationContext<T>, bool>? second) =>
        first is null ? second
        : second is null ? first
        : (model, ctx) => first(model, ctx) && second(model, ctx);

    private sealed record ConditionalDescriptor<T>(RuleDescriptor Descriptor, Func<T, bool>? Condition, bool BranchNumeric, bool BranchUlid);

    private sealed record CompileContext<T, TProperty>(
        string FieldKey,
        string? PrefixedFieldKey,
        Type? ModelType,
        bool HasUnconditionalNullable,
        bool HasUnconditionalSometimes,
        Func<T, bool>? SometimesActive,
        Func<T, bool>? NullableActive,
        bool HasUnconditionalRequired,
        Func<T, bool>? RequiredActive,
        bool TreatAsNumeric,
        bool HasUnconditionalUlid,
        bool StopOnFirstFailure,
        IReadOnlyDictionary<string, string> Messages,
        IReadOnlyDictionary<string, string> Attributes,
        string? CustomName,
        Func<T, ValidationContext<T>, TProperty>? ValueGetter,
        Func<T, bool>? ExcludeGuard);
}

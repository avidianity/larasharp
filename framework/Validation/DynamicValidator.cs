using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation.Rules;
using System.Collections;
using System.Globalization;

namespace Larasharp.Framework.Validation;

/// <summary>Ad-hoc dictionary validator created by <see cref="Make"/>.</summary>
public sealed class DynamicValidator
{
    private static readonly IReadOnlyDictionary<string, string> EmptyMap =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private readonly IReadOnlyDictionary<string, object?> data;
    private readonly IReadOnlyDictionary<string, RuleSpec> rules;
    private readonly IReadOnlyDictionary<string, string> messages;
    private readonly IReadOnlyDictionary<string, string> attributes;
    private bool stopOnFirstFailure;

    internal DynamicValidator(
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyDictionary<string, RuleSpec> rules,
        IReadOnlyDictionary<string, string>? messages,
        IReadOnlyDictionary<string, string>? attributes,
        IServiceProvider? services)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
        this.messages = messages ?? EmptyMap;
        this.attributes = attributes ?? EmptyMap;
        Services = services;
    }

    internal IServiceProvider? Services { get; }

    /// <summary>Creates a <see cref="DynamicValidator"/> for ad-hoc dictionary payloads with dot-notation and wildcard paths.</summary>
    public static DynamicValidator Make(
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyDictionary<string, RuleSpec> rules,
        IReadOnlyDictionary<string, string>? messages = null,
        IReadOnlyDictionary<string, string>? attributes = null,
        IServiceProvider? services = null) =>
        new(data, rules, messages, attributes, services);

    /// <summary>Stops evaluating remaining fields and rules after the first validation failure.</summary>
    public DynamicValidator StopOnFirstFailure(bool stop = true)
    {
        stopOnFirstFailure = stop;
        return this;
    }

    /// <summary>Runs all configured rules and returns a <see cref="ValidationResult"/> without throwing.</summary>
    public async Task<ValidationResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        ValidateAllRuleDefinitions();
        using var serviceScope = ValidationSetup.UseServices(Services ?? ValidationSetup.CurrentServices);
        var normalized = DynamicDataNormalizer.NormalizeRoot(data);
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var validatedEntries = new List<ValidatedEntry>();
        var prepared = PreparePatterns(normalized, out var excludedPaths);
        var patternsWithChildren = CollectPatternsWithChildren();

        foreach (var entry in prepared)
        {
            var activeFields = entry.Fields
                .Where(f => !excludedPaths.Contains(f.ConcretePath) && !f.ConcretePath.HasAncestorIn(excludedPaths))
                .ToList();
            var stopped = await EvaluatePatternAsync(
                normalized, entry.Pattern, entry.ExpandedRules, activeFields,
                errors, validatedEntries, cancellationToken).ConfigureAwait(false);
            if (stopped) break;
        }

        return BuildResult(errors, BuildValidatedTree(validatedEntries, excludedPaths, patternsWithChildren));
    }

    /// <summary>Runs validation and returns the validated data, or throws an HTTP 422 <see cref="HttpException"/> on failure.</summary>
    public async Task<IReadOnlyDictionary<string, object?>> ValidateAsync(CancellationToken cancellationToken = default)
    {
        var result = await CheckAsync(cancellationToken).ConfigureAwait(false);
        if (result.Fails) throw HttpException.Validation(result.Errors);
        return result.Validated();
    }

    private void ValidateAllRuleDefinitions()
    {
        foreach (var (pattern, spec) in rules)
        {
            if (spec is not null) RuleArgumentValidator.ValidateDescriptors(spec.Rules, pattern, modelType: null);
        }
    }

    private List<PreparedPattern> PreparePatterns(
        Dictionary<string, object?> normalized,
        out HashSet<ConcretePath> excludedPaths)
    {
        excludedPaths = [];
        var prepared = new List<PreparedPattern>(rules.Count);
        foreach (var (pattern, spec) in rules)
        {
            if (spec is null) continue;
            var expanded = RuleCompiler.Expand(spec.Rules);
            var fields = DataPathResolver.Expand(normalized, pattern);
            foreach (var field in fields)
            {
                if (DynamicRuleEvaluator.IsExcluded(expanded, normalized, field.WildcardKeys))
                {
                    excludedPaths.Add(field.ConcretePath);
                }
            }

            prepared.Add(new PreparedPattern(pattern, expanded, fields));
        }

        return prepared;
    }

    private HashSet<string> CollectPatternsWithChildren()
    {
        var parents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (pattern, spec) in rules)
        {
            if (spec is null) continue;
            for (var i = 0; i < pattern.Length; i++)
            {
                if (pattern[i] == '.')
                {
                    parents.Add(pattern[..i]);
                }
            }
        }

        return parents;
    }

    private async Task<bool> EvaluatePatternAsync(
        Dictionary<string, object?> normalized,
        string pattern,
        List<RuleDescriptor> expandedRules,
        List<DataPathResolver.ResolvedField> activeFields,
        Dictionary<string, List<string>> errors,
        List<ValidatedEntry> validatedEntries,
        CancellationToken cancellationToken)
    {
        var distinctDuplicates = DataPathResolver.FindWildcardDistinctDuplicates(pattern, expandedRules, activeFields);
        var isWildcard = pattern.Contains('*', StringComparison.Ordinal);
        var forEachRules = expandedRules.OfType<ForEachRule>().ToList();
        var nonForEachRules = forEachRules.Count == 0
            ? expandedRules
            : expandedRules.Where(static r => r is not ForEachRule).ToList();

        foreach (var field in activeFields)
        {
            if (await EvaluateFieldAsync(
                    normalized, field, pattern, nonForEachRules, forEachRules,
                    distinctDuplicates, isWildcard, errors, validatedEntries, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> EvaluateFieldAsync(
        Dictionary<string, object?> normalized,
        DataPathResolver.ResolvedField field,
        string pattern,
        List<RuleDescriptor> nonForEachRules,
        List<ForEachRule> forEachRules,
        HashSet<ConcretePath> distinctDuplicates,
        bool isWildcard,
        Dictionary<string, List<string>> errors,
        List<ValidatedEntry> validatedEntries,
        CancellationToken cancellationToken)
    {
        var fieldErrors = await DynamicRuleEvaluator.EvaluateKeyedAsync(
            normalized, field.Path, pattern, field.Present, field.Value, nonForEachRules,
            messages, attributes, field.WildcardKeys, stopOnFirstFailure, cancellationToken,
            skipDistinct: isWildcard, services: Services).ConfigureAwait(false);

        AppendDistinctErrorIfNeeded(fieldErrors, field, pattern, distinctDuplicates);
        if (RecordKeyedErrors(errors, fieldErrors)) return true;

        var (forEachFailed, validatedValue) = await EvaluateForEachRulesAsync(
            normalized, field, pattern, forEachRules, errors, cancellationToken).ConfigureAwait(false);
        if (forEachFailed && stopOnFirstFailure) return true;

        if (fieldErrors.Count == 0 && !forEachFailed && field.Present)
            validatedEntries.Add(new ValidatedEntry(field.ConcretePath, pattern, validatedValue));

        return false;
    }

    private void AppendDistinctErrorIfNeeded(
        List<(string Path, string Message)> fieldErrors,
        DataPathResolver.ResolvedField field,
        string pattern,
        HashSet<ConcretePath> distinctDuplicates)
    {
        if (distinctDuplicates.Contains(field.ConcretePath) && (!stopOnFirstFailure || fieldErrors.Count == 0))
            fieldErrors.Add((field.Path, ResolveDistinctMessage(field.Path, pattern)));
    }

    private bool RecordKeyedErrors(Dictionary<string, List<string>> errors, List<(string Path, string Message)> fieldErrors)
    {
        if (fieldErrors.Count == 0) return false;
        foreach (var (path, message) in fieldErrors)
        {
            if (!errors.TryGetValue(path, out var list)) errors[path] = list = [];
            list.Add(message);
        }

        return stopOnFirstFailure;
    }

    private async Task<(bool Failed, object? ValidatedValue)> EvaluateForEachRulesAsync(
        Dictionary<string, object?> normalized,
        DataPathResolver.ResolvedField field,
        string pattern,
        List<ForEachRule> forEachRules,
        Dictionary<string, List<string>> errors,
        CancellationToken cancellationToken)
    {
        if (forEachRules.Count == 0 || field.Value is null) return (false, field.Value);
        if (field.Value is not IEnumerable items || field.Value is string)
        {
            var displayName = DynamicRuleEvaluator.ResolveDisplayName(field.Path, pattern, attributes);
            AddErrors(errors, field.Path, [$"The {displayName} field must be an array."]);
            return (true, field.Value);
        }

        var itemList = items.Cast<object?>().ToList();
        var excludedIndices = new HashSet<int>();
        var anyFailed = false;
        var anyFiltered = false;
        foreach (var forEach in forEachRules)
        {
            var (failed, modified) = await EvaluateSingleForEachAsync(
                normalized, field, pattern, itemList, forEach, excludedIndices, errors, cancellationToken).ConfigureAwait(false);
            anyFiltered |= modified;
            if (failed) { anyFailed = true; if (stopOnFirstFailure) return (true, field.Value); }
        }

        if (excludedIndices.Count == 0 && !anyFiltered) return (anyFailed, field.Value);
        var filtered = itemList.Where((_, idx) => !excludedIndices.Contains(idx)).ToList();
        return (anyFailed, filtered);
    }

    private async Task<(bool Failed, bool Modified)> EvaluateSingleForEachAsync(
        Dictionary<string, object?> normalized,
        DataPathResolver.ResolvedField field,
        string pattern,
        List<object?> items,
        ForEachRule forEach,
        HashSet<int> excludedIndices,
        Dictionary<string, List<string>> errors,
        CancellationToken cancellationToken)
    {
        var expandedItemRules = RuleCompiler.Expand(forEach.ItemRules);
        var itemPattern = $"{pattern}.*";
        var anyFailed = false;
        var modified = false;
        for (var i = 0; i < items.Count; i++)
        {
            if (excludedIndices.Contains(i)) continue;
            var key = i.ToString(CultureInfo.InvariantCulture);
            var itemKeys = field.WildcardKeys.Concat([key]).ToArray();
            if (DynamicRuleEvaluator.IsExcluded(expandedItemRules, normalized, itemKeys, itemInstance: items[i]))
            {
                excludedIndices.Add(i);
                continue;
            }

            var itemPath = field.ConcretePath.Append(new ConcretePath.Segment(key, InList: true, i));
            var itemErrors = await DynamicRuleEvaluator.EvaluateKeyedAsync(
                normalized, itemPath.DisplayPath, itemPattern, present: true, items[i], expandedItemRules,
                messages, attributes, itemKeys, stopOnFirstFailure, cancellationToken,
                services: Services, itemInstance: items[i]).ConfigureAwait(false);
            if (itemErrors.Count > 0)
            {
                RecordKeyedErrors(errors, itemErrors);
                anyFailed = true;
                if (stopOnFirstFailure) return (true, modified);
            }
            else if (DynamicExclusionFilter.TryFilterNestedForEach(items[i], expandedItemRules, normalized, itemKeys, out var filteredItem))
            {
                items[i] = filteredItem;
                modified = true;
            }
        }

        return (anyFailed, modified);
    }

    private string ResolveDistinctMessage(string path, string pattern)
    {
        var displayName = DynamicRuleEvaluator.ResolveDisplayName(path, pattern, attributes);
        if (messages.TryGetValue($"{path}.distinct", out var custom)
            || messages.TryGetValue($"{pattern}.distinct", out custom)
            || messages.TryGetValue("distinct", out custom))
            return custom.Replace(":attribute", displayName, StringComparison.Ordinal);
        return $"The {displayName} field has a duplicate value.";
    }

    private static Dictionary<string, object?> BuildValidatedTree(
        List<ValidatedEntry> entries,
        HashSet<ConcretePath> excludedPaths,
        HashSet<string> patternsWithChildren)
    {
        var ancestorPaths = new HashSet<ConcretePath>();
        foreach (var entry in entries) entry.ConcretePath.AddProperAncestorsTo(ancestorPaths);
        foreach (var excluded in excludedPaths) excluded.AddProperAncestorsTo(ancestorPaths);

        var validated = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!ancestorPaths.Contains(entry.ConcretePath)
                && (entry.Value is null || !patternsWithChildren.Contains(entry.Pattern)))
                DataPathResolver.SetValidated(validated, entry.ConcretePath, DynamicDataNormalizer.DeepCopy(entry.Value));
        }

        return DataPathResolver.MaterializeLists(validated);
    }

    private static void AddErrors(Dictionary<string, List<string>> target, string path, List<string> fieldErrors)
    {
        if (!target.TryGetValue(path, out var list)) target[path] = list = [];
        list.AddRange(fieldErrors);
    }

    private static ValidationResult BuildResult(Dictionary<string, List<string>> errors, Dictionary<string, object?> validated) =>
        new(
            errors.ToDictionary(static pair => pair.Key, static pair => pair.Value.ToArray(), StringComparer.Ordinal),
            validated);

    private sealed record PreparedPattern(string Pattern, List<RuleDescriptor> ExpandedRules, List<DataPathResolver.ResolvedField> Fields);

    private sealed record ValidatedEntry(ConcretePath ConcretePath, string Pattern, object? Value);
}

using Larasharp.Framework.Validation.Rules;
using System.Collections;
using System.Globalization;

namespace Larasharp.Framework.Validation;

/// <summary>Recursively filters excluded items from nested <see cref="ForEachRule"/> values for <see cref="ValidationResult.Validated"/>.</summary>
internal static class DynamicExclusionFilter
{
    public static bool TryFilterNestedForEach(
        object? value,
        IReadOnlyList<RuleDescriptor> expanded,
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyList<string> wildcardKeys,
        out object? filtered)
    {
        var nested = expanded.OfType<ForEachRule>().ToList();
        if (nested.Count == 0 || value is not IEnumerable items || value is string)
        {
            filtered = value;
            return false;
        }

        var current = items.Cast<object?>().ToList();
        var modified = false;
        foreach (var forEach in nested)
        {
            modified |= FilterSingleLevel(current, RuleCompiler.Expand(forEach.ItemRules), data, wildcardKeys);
        }

        filtered = modified ? current : value;
        return modified;
    }

    private static bool FilterSingleLevel(
        List<object?> items,
        IReadOnlyList<RuleDescriptor> expandedItemRules,
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyList<string> wildcardKeys)
    {
        var modified = false;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            var itemKeys = wildcardKeys.Concat([i.ToString(CultureInfo.InvariantCulture)]).ToArray();
            if (DynamicRuleEvaluator.IsExcluded(expandedItemRules, data, itemKeys, itemInstance: items[i]))
            {
                items.RemoveAt(i);
                modified = true;
                continue;
            }

            if (TryFilterNestedForEach(items[i], expandedItemRules, data, itemKeys, out var nestedFiltered))
            {
                items[i] = nestedFiltered;
                modified = true;
            }
        }

        return modified;
    }
}

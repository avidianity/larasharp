using Larasharp.Framework.Validation.Rules;

namespace Larasharp.Framework.Validation;

/// <summary>Resolves custom Laravel validation messages and substitutes standard placeholders.</summary>
internal static class RuleMessageFormatter
{
    private static readonly Dictionary<string, Func<string, string[], string>> SpecificReplacers = new(StringComparer.Ordinal)
    {
        ["min"] = static (t, a) => t.Replace(":min", a[0], StringComparison.Ordinal),
        ["min_digits"] = static (t, a) => t.Replace(":min", a[0], StringComparison.Ordinal),
        ["max"] = static (t, a) => t.Replace(":max", a[0], StringComparison.Ordinal),
        ["max_digits"] = static (t, a) => t.Replace(":max", a[0], StringComparison.Ordinal),
        ["size"] = static (t, a) => t.Replace(":size", a[0], StringComparison.Ordinal),
        ["digits"] = static (t, a) => t.Replace(":digits", a[0], StringComparison.Ordinal).Replace(":value", a[0], StringComparison.Ordinal),
        ["between"] = ReplaceRange,
        ["digits_between"] = ReplaceRange,
        ["decimal"] = ReplaceRange,
        ["date_format"] = static (t, a) => t.Replace(":format", string.Join(", ", a), StringComparison.Ordinal),
        ["after"] = static (t, a) => t.Replace(":date", a[0], StringComparison.Ordinal),
        ["after_or_equal"] = static (t, a) => t.Replace(":date", a[0], StringComparison.Ordinal),
        ["before"] = static (t, a) => t.Replace(":date", a[0], StringComparison.Ordinal),
        ["before_or_equal"] = static (t, a) => t.Replace(":date", a[0], StringComparison.Ordinal),
        ["date_equals"] = static (t, a) => t.Replace(":date", a[0], StringComparison.Ordinal),
    };

    public static string? Resolve(
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        string fieldKey,
        string? prefixedFieldKey,
        string ruleName,
        RuleDescriptor descriptor)
    {
        if (messages.Count == 0 || !TryLookup(messages, fieldKey, prefixedFieldKey, ruleName, out var template))
        {
            return null;
        }

        return Format(template, ruleName, descriptor, attributes);
    }

    public static string? ResolveAttribute(
        IReadOnlyDictionary<string, string> attributes,
        string fieldKey,
        string? prefixedFieldKey)
    {
        if (attributes.Count == 0) return null;
        if (prefixedFieldKey is not null && attributes.TryGetValue(prefixedFieldKey, out var prefixed)) return prefixed;
        return attributes.TryGetValue(fieldKey, out var direct) ? direct : null;
    }

    public static string Format(string template, string ruleName, RuleDescriptor descriptor, IReadOnlyDictionary<string, string> attributes)
    {
        var result = template.Replace(":attribute", "{PropertyName}", StringComparison.Ordinal);
        if (descriptor is DateConstraintRule dateRule)
        {
            return ApplyDateConstraintPlaceholders(result, ruleName, dateRule, attributes);
        }

        if (descriptor is not NamedRule named || named.Arguments.Count == 0)
        {
            return result;
        }

        var args = named.Arguments.Select(static a => a?.ToString() ?? string.Empty).ToArray();
        return ApplyNamedPlaceholders(result, named.Name, args, attributes);
    }

    private static bool TryLookup(
        IReadOnlyDictionary<string, string> messages,
        string fieldKey,
        string? prefixedFieldKey,
        string ruleName,
        out string template)
    {
        if (prefixedFieldKey is not null && messages.TryGetValue($"{prefixedFieldKey}.{ruleName}", out template!))
        {
            return true;
        }

        return messages.TryGetValue($"{fieldKey}.{ruleName}", out template!)
            || messages.TryGetValue(ruleName, out template!);
    }

    private static string ApplyNamedPlaceholders(
        string text,
        string ruleName,
        string[] args,
        IReadOnlyDictionary<string, string> attributes)
    {
        if (SpecificReplacers.TryGetValue(ruleName, out var replacer))
        {
            text = replacer(text, args);
        }

        var first = args[0];
        var otherName = attributes.TryGetValue(first, out var attr) ? attr : first.Replace('_', ' ');
        var values = args.Length > 1 && IsFieldAndValuesRule(ruleName)
            ? string.Join(", ", args[1..])
            : string.Join(", ", args);

        return text
            .Replace(":other", otherName, StringComparison.Ordinal)
            .Replace(":values", values, StringComparison.Ordinal)
            .Replace(":value", args.Length > 1 ? args[1] : first, StringComparison.Ordinal);
    }

    private static string ApplyDateConstraintPlaceholders(
        string text,
        string ruleName,
        DateConstraintRule dateRule,
        IReadOnlyDictionary<string, string> attributes)
    {
        if (ruleName == "date_format" && dateRule.Formats.Count > 0)
        {
            return text.Replace(":format", string.Join(", ", dateRule.Formats), StringComparison.Ordinal);
        }

        var constraint = dateRule.Constraints.FirstOrDefault(c => c.Operator == ruleName);
        if (constraint is null)
        {
            return text;
        }

        var target = attributes.TryGetValue(constraint.Target, out var attr) ? attr : constraint.Target;
        return text.Replace(":date", target, StringComparison.Ordinal);
    }

    private static string ReplaceRange(string text, string[] args) =>
        args.Length > 1
            ? text.Replace(":min", args[0], StringComparison.Ordinal).Replace(":max", args[1], StringComparison.Ordinal)
            : text.Replace(":min", args[0], StringComparison.Ordinal);

    private static bool IsFieldAndValuesRule(string ruleName) =>
        ruleName.EndsWith("_if", StringComparison.Ordinal) || ruleName.EndsWith("_unless", StringComparison.Ordinal);
}

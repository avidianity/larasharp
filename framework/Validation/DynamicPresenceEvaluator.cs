using Larasharp.Framework.Validation.Rules;
using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Evaluates Laravel presence, missing, and filled rules using key-existence semantics for dynamic payloads.</summary>
internal static class DynamicPresenceEvaluator
{
    private delegate (bool Passed, string Fallback) RuleCheck(
        NamedRule named, bool present, object? value, string displayName, PresenceLookupBox box);

    private static readonly Dictionary<string, RuleCheck> Checks = new(StringComparer.Ordinal)
    {
        ["filled"] = static (_, p, v, d, _) => (!p || PresenceState.IsFilled(v), $"The {d} field must have a value."),
        ["present"] = static (_, p, _, d, _) => (p, $"The {d} field must be present."),
        ["present_if"] = static (n, p, _, d, b) => (!MatchesField(n, b) || p, $"The {d} field must be present."),
        ["present_unless"] = static (n, p, _, d, b) => (MatchesField(n, b) || p, $"The {d} field must be present."),
        ["present_with"] = static (n, p, _, d, b) => (!AnyFilled(n, b) || p, $"The {d} field must be present."),
        ["present_with_all"] = static (n, p, _, d, b) => (!AllFilled(n, b) || p, $"The {d} field must be present."),
        ["missing"] = static (_, p, _, d, _) => (!p, $"The {d} field must be missing."),
        ["missing_if"] = static (n, p, _, d, b) => (!MatchesField(n, b) || !p, $"The {d} field must be missing."),
        ["missing_unless"] = static (n, p, _, d, b) => (MatchesField(n, b) || !p, $"The {d} field must be missing."),
        ["missing_with"] = static (n, p, _, d, b) => (!AnyFilled(n, b) || !p, $"The {d} field must be missing."),
        ["missing_with_all"] = static (n, p, _, d, b) => (!AllFilled(n, b) || !p, $"The {d} field must be missing."),
    };

    public static bool TryEvaluate(
        NamedRule named,
        bool present,
        object? value,
        string path,
        string pattern,
        string displayName,
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyList<string> wildcardKeys,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        object? rootInstance,
        object? itemInstance,
        out string? error)
    {
        if (!Checks.TryGetValue(named.Name, out var check))
        {
            error = null;
            return false;
        }

        var box = new PresenceLookupBox(data, wildcardKeys, rootInstance, itemInstance);
        var (passed, fallback) = check(named, present, value, displayName, box);
        if (passed)
        {
            error = null;
            return true;
        }

        var merged = DynamicRuleEvaluator.ResolvePatternMessages(messages, path, pattern);
        var custom = RuleMessageFormatter.Resolve(merged, attributes, path, pattern, named.Name, named);
        error = custom is null ? fallback : custom.Replace("{PropertyName}", displayName, StringComparison.Ordinal);
        return true;
    }

    private static bool MatchesField(NamedRule named, PresenceLookupBox box)
    {
        var target = named.Arguments.Count > 0 ? named.Arguments[0]?.ToString() ?? string.Empty : string.Empty;
        var expected = named.Arguments.Skip(1).ToArray();
        return FieldAccessor.MatchesAnyValue(FieldAccessor.GetValue(box, target), expected);
    }

    private static bool AnyFilled(NamedRule named, PresenceLookupBox box) =>
        named.Arguments.Any(arg =>
            arg?.ToString() is { Length: > 0 } name
            && PresenceState.IsFilled(FieldAccessor.GetValue(box, name)));

    private static bool AllFilled(NamedRule named, PresenceLookupBox box) =>
        named.Arguments.All(arg =>
            arg?.ToString() is { Length: > 0 } name
            && PresenceState.IsFilled(FieldAccessor.GetValue(box, name)));

    private sealed class PresenceLookupBox(
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyList<string> wildcardKeys,
        object? rootInstance,
        object? itemInstance) : DynamicRuleEvaluator.IDynamicFieldBox
    {
        public IReadOnlyDictionary<string, object?> Data { get; } = data;

        public IReadOnlyList<string> WildcardKeys { get; } = wildcardKeys;

        public IServiceProvider? Services => null;

        public object? RootInstance { get; } = rootInstance;

        public object? ItemInstance { get; } = itemInstance;
    }
}

using System.Collections;
using Larasharp.Framework.Context.Contracts;

namespace Larasharp.Framework.Testing;

/// <summary>Fluent assertions for visible and hidden entries in <see cref="IContextRepository"/>.</summary>
public static class ContextAssertions
{
    /// <summary>Asserts that visible context contains <paramref name="key"/>.</summary>
    public static IContextRepository AssertHas(this IContextRepository context, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!context.Has(key))
            throw new TestAssertionException($"Expected visible context to contain key '{key}'. Actual keys: {FormatKeys(context.All())}.");
        return context;
    }

    /// <summary>Asserts that visible context contains <paramref name="key"/> with <paramref name="expectedValue"/>.</summary>
    public static IContextRepository AssertHas(this IContextRepository context, string key, object? expectedValue)
    {
        context.AssertHas(key);
        var actual = context.Get(key);
        if (!ValuesEqual(actual, expectedValue))
        {
            throw new TestAssertionException(
                $"Expected visible context key '{key}' to equal {FormatValue(expectedValue)}, found {FormatValue(actual)}.");
        }
        return context;
    }

    /// <summary>Asserts that visible context does not contain <paramref name="key"/>.</summary>
    public static IContextRepository AssertMissing(this IContextRepository context, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (context.Has(key))
        {
            throw new TestAssertionException(
                $"Expected visible context key '{key}' to be missing, found {FormatValue(context.Get(key))}.");
        }
        return context;
    }

    /// <summary>Asserts that hidden context contains <paramref name="key"/>.</summary>
    public static IContextRepository AssertHasHidden(this IContextRepository context, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!context.HasHidden(key))
        {
            throw new TestAssertionException(
                $"Expected hidden context to contain key '{key}'. Actual hidden keys: {FormatKeys(context.AllHidden())}.");
        }
        return context;
    }

    /// <summary>Asserts that hidden context contains <paramref name="key"/> with <paramref name="expectedValue"/> without exposing values in errors.</summary>
    public static IContextRepository AssertHasHidden(this IContextRepository context, string key, object? expectedValue)
    {
        context.AssertHasHidden(key);
        var actual = context.GetHidden(key);
        if (!ValuesEqual(actual, expectedValue))
        {
            throw new TestAssertionException(
                $"Expected hidden context key '{key}' to match expected value, but the actual hidden value differed (value redacted).");
        }
        return context;
    }

    /// <summary>Asserts that hidden context does not contain <paramref name="key"/>.</summary>
    public static IContextRepository AssertMissingHidden(this IContextRepository context, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (context.HasHidden(key))
        {
            throw new TestAssertionException(
                $"Expected hidden context key '{key}' to be missing, but it is present (value redacted).");
        }
        return context;
    }

    /// <summary>Asserts that both visible and hidden context contain no entries.</summary>
    public static IContextRepository AssertEmpty(this IContextRepository context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var visible = context.All();
        var hidden = context.AllHidden();
        if (visible.Count == 0 && hidden.Count == 0)
            return context;

        var parts = new List<string>(2);
        if (visible.Count > 0)
            parts.Add($"visible keys: {FormatKeys(visible)}");
        if (hidden.Count > 0)
            parts.Add($"hidden keys (values redacted): {FormatKeys(hidden)}");
        throw new TestAssertionException($"Expected context to be empty, found {string.Join("; ", parts)}.");
    }

    /// <summary>Asserts that visible context matches <paramref name="expected"/> keys and values exactly.</summary>
    public static IContextRepository AssertExact(
        this IContextRepository context,
        IDictionary<string, object?> expected)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(expected);

        var actual = context.All();
        var differences = FindDifferences(actual, expected);
        if (differences.Count > 0)
        {
            throw new TestAssertionException(
                $"Visible context did not match expected entries: {string.Join("; ", differences)}. Actual keys: {FormatKeys(actual)}.");
        }

        return context;
    }

    private static List<string> FindDifferences(
        IReadOnlyDictionary<string, object?> actual,
        IDictionary<string, object?> expected)
    {
        var differences = new List<string>();
        foreach (var (key, expectedValue) in expected.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!actual.TryGetValue(key, out var actualValue))
                differences.Add($"missing '{key}'");
            else if (!ValuesEqual(actualValue, expectedValue))
                differences.Add($"key '{key}' expected {FormatValue(expectedValue)}, found {FormatValue(actualValue)}");
        }

        foreach (var key in actual.Keys.Order(StringComparer.Ordinal))
        {
            if (!expected.ContainsKey(key))
                differences.Add($"unexpected '{key}' ({FormatValue(actual[key])})");
        }

        return differences;
    }

    private static bool ValuesEqual(object? actual, object? expected)
    {
        if (ReferenceEquals(actual, expected))
            return true;
        if (actual is null || expected is null)
            return false;
        if (Equals(actual, expected))
            return true;
        if (actual is not string && expected is not string && actual is IEnumerable left && expected is IEnumerable right)
            return SequencesEqual(left, right);
        return false;
    }

    private static bool SequencesEqual(IEnumerable left, IEnumerable right)
    {
        var leftItems = left.Cast<object?>().ToList();
        var rightItems = right.Cast<object?>().ToList();
        if (leftItems.Count != rightItems.Count)
            return false;
        for (var i = 0; i < leftItems.Count; i++)
        {
            if (!ValuesEqual(leftItems[i], rightItems[i]))
                return false;
        }
        return true;
    }

    private static string FormatKeys(IReadOnlyDictionary<string, object?> values) =>
        values.Count == 0 ? "<none>" : string.Join(", ", values.Keys.Order(StringComparer.Ordinal));

    private static string FormatValue(object? value) => value switch
    {
        null => "<null>",
        string text => $"'{text}'",
        IEnumerable sequence => "[" + string.Join(", ", sequence.Cast<object?>().Select(FormatValue)) + "]",
        _ => value.ToString() ?? "<null>",
    };
}

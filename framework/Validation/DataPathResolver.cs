using System.Collections;
using System.Globalization;

namespace Larasharp.Framework.Validation;

/// <summary>Expands dot-notation and wildcard paths against dictionary payloads and rebuilds validated trees.</summary>
internal static class DataPathResolver
{
    public static string[] ResolveSiblingSegments(string targetPattern, IReadOnlyList<string> wildcardKeys)
    {
        var segments = targetPattern.Split('.');
        if (wildcardKeys.Count == 0)
        {
            return segments;
        }

        var keyIndex = 0;
        for (var i = 0; i < segments.Length && keyIndex < wildcardKeys.Count; i++)
        {
            if (segments[i] == "*")
            {
                segments[i] = wildcardKeys[keyIndex++];
            }
        }

        return segments;
    }

    public static List<ResolvedField> Expand(IReadOnlyDictionary<string, object?> data, string pattern)
    {
        var segments = pattern.Split('.');
        var results = new List<ResolvedField>();
        Traverse(data, segments, 0, [], [], results);
        return results;
    }

    public static void SetValidated(
        Dictionary<string, object?> target,
        ConcretePath concretePath,
        object? value) =>
        SetAt(target, concretePath.Segments, 0, value);

    public static Dictionary<string, object?> MaterializeLists(Dictionary<string, object?> root)
    {
        var result = new Dictionary<string, object?>(root.Count, StringComparer.Ordinal);
        foreach (var (key, value) in root)
        {
            result[key] = MaterializeNode(value);
        }

        return result;
    }

    public static HashSet<ConcretePath> FindWildcardDistinctDuplicates(
        string pattern,
        List<Rules.RuleDescriptor> expandedRules,
        List<ResolvedField> activeFields)
    {
        var duplicates = new HashSet<ConcretePath>();
        if (!pattern.Contains('*', StringComparison.Ordinal)) return duplicates;
        var distinctRule = expandedRules.FirstOrDefault(static d => d is Rules.DistinctRule or Rules.NamedRule { Name: "distinct" });
        if (distinctRule is null) return duplicates;

        var (strict, ignoreCase) = distinctRule is Rules.DistinctRule d
            ? (d.StrictMode, d.CaseInsensitive)
            : (((Rules.NamedRule)distinctRule).Arguments.Any(static a => string.Equals(a?.ToString(), "strict", StringComparison.OrdinalIgnoreCase)),
               ((Rules.NamedRule)distinctRule).Arguments.Any(static a => string.Equals(a?.ToString(), "ignore_case", StringComparison.OrdinalIgnoreCase)));
        var seen = new Dictionary<object, List<ConcretePath>>(new Validators.DistinctComparer(strict, ignoreCase));
        foreach (var field in activeFields)
        {
            if (!field.Present || field.Value is null) continue;
            if (!seen.TryGetValue(field.Value, out var paths)) seen[field.Value] = paths = [];
            paths.Add(field.ConcretePath);
        }

        foreach (var paths in seen.Values)
            if (paths.Count > 1) duplicates.UnionWith(paths);
        return duplicates;
    }

    private static object? MaterializeNode(object? node) => node switch
    {
        SparseList sparse => sparse.Values.Select(MaterializeNode).ToList(),
        Dictionary<string, object?> dict => MaterializeLists(dict),
        _ => node,
    };

    private static void Traverse(
        object? current,
        string[] segments,
        int index,
        List<ConcretePath.Segment> built,
        List<string> wildcardKeys,
        List<ResolvedField> results)
    {
        if (index == segments.Length)
        {
            results.Add(new ResolvedField(new ConcretePath([.. built]), Present: true, current, [.. wildcardKeys]));
            return;
        }

        var segment = segments[index];
        if (segment == "*")
        {
            TraverseWildcard(current, segments, index, built, wildcardKeys, results);
            return;
        }

        var listIdx = -1;
        var inList = IsSequenceContainer(current) && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out listIdx);
        var nextSegment = inList ? new ConcretePath.Segment(segment, InList: true, listIdx) : new ConcretePath.Segment(segment, InList: false);
        if (FieldAccessor.TryGetSegment(current, segment, out var child))
        {
            built.Add(nextSegment);
            Traverse(child, segments, index + 1, built, wildcardKeys, results);
            built.RemoveAt(built.Count - 1);
            return;
        }

        if (!segments.Skip(index + 1).Contains("*"))
        {
            var missing = new List<ConcretePath.Segment>(built.Count + (segments.Length - index));
            missing.AddRange(built);
            missing.Add(nextSegment);
            for (var i = index + 1; i < segments.Length; i++)
            {
                missing.Add(new ConcretePath.Segment(segments[i], InList: false));
            }

            results.Add(new ResolvedField(new ConcretePath(missing), Present: false, null, [.. wildcardKeys]));
        }
    }

    private static void TraverseWildcard(
        object? current,
        string[] segments,
        int index,
        List<ConcretePath.Segment> built,
        List<string> wildcardKeys,
        List<ResolvedField> results)
    {
        if (TryIterateDictionary(current, out var entries))
        {
            foreach (var (key, val) in entries)
            {
                wildcardKeys.Add(key);
                built.Add(new ConcretePath.Segment(key, InList: false));
                Traverse(val, segments, index + 1, built, wildcardKeys, results);
                built.RemoveAt(built.Count - 1);
                wildcardKeys.RemoveAt(wildcardKeys.Count - 1);
            }

            return;
        }

        if (current is not IEnumerable items || current is string)
        {
            return;
        }

        var itemIndex = 0;
        foreach (var item in items)
        {
            var key = itemIndex.ToString(CultureInfo.InvariantCulture);
            wildcardKeys.Add(key);
            built.Add(new ConcretePath.Segment(key, InList: true, itemIndex));
            Traverse(item, segments, index + 1, built, wildcardKeys, results);
            built.RemoveAt(built.Count - 1);
            wildcardKeys.RemoveAt(wildcardKeys.Count - 1);
            itemIndex++;
        }
    }

    private static bool TryIterateDictionary(object? container, out List<(string Key, object? Value)> entries)
    {
        if (container is IReadOnlyDictionary<string, object?> ro)
        {
            entries = ro.Select(static kv => (kv.Key, kv.Value)).ToList();
            return true;
        }

        if (container is IDictionary<string, object?> rw)
        {
            entries = rw.Select(static kv => (kv.Key, kv.Value)).ToList();
            return true;
        }

        if (container is IDictionary nonGeneric)
        {
            entries = [];
            foreach (DictionaryEntry entry in nonGeneric)
            {
                entries.Add((entry.Key?.ToString() ?? string.Empty, entry.Value));
            }

            return true;
        }

        entries = [];
        return false;
    }

    private static bool IsSequenceContainer(object? container) =>
        container is IEnumerable and not string and not IDictionary
        && container is not IReadOnlyDictionary<string, object?>
        && container is not IDictionary<string, object?>;

    private static void SetAt(
        object container,
        IReadOnlyList<ConcretePath.Segment> segments,
        int index,
        object? value)
    {
        var segment = segments[index];
        var isLast = index == segments.Count - 1;
        if (container is Dictionary<string, object?> dict)
        {
            if (isLast) { dict[segment.Key] = value; return; }
            dict.TryGetValue(segment.Key, out var existing);
            SetNested(existing, child => dict[segment.Key] = child, segments, index + 1, value);
            return;
        }

        var list = (SparseList)container;
        if (isLast) { list[segment.ListIndex] = value; return; }
        list.TryGetValue(segment.ListIndex, out var existingItem);
        SetNested(existingItem, child => list[segment.ListIndex] = child, segments, index + 1, value);
    }

    private static void SetNested(
        object? existing,
        Action<object> assign,
        IReadOnlyList<ConcretePath.Segment> segments,
        int nextIndex,
        object? value)
    {
        object nextContainer;
        if (segments[nextIndex].InList)
        {
            nextContainer = existing as SparseList ?? new SparseList();
        }
        else
        {
            nextContainer = existing as Dictionary<string, object?> ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        if (!ReferenceEquals(existing, nextContainer)) assign(nextContainer);
        SetAt(nextContainer, segments, nextIndex, value);
    }

    private sealed class SparseList : SortedDictionary<int, object?>;

    internal sealed record ResolvedField(
        ConcretePath ConcretePath,
        bool Present,
        object? Value,
        IReadOnlyList<string> WildcardKeys)
    {
        public string Path => ConcretePath.DisplayPath;
    }
}

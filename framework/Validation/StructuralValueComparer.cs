using System.Collections;
using System.Globalization;

namespace Larasharp.Framework.Validation;

/// <summary>Recursive structural equality and hashing for dictionaries, sequences, numbers, and scalars.</summary>
internal static class StructuralValueComparer
{
    public static bool AreEqual(object? left, object? right, bool strict = false, bool ignoreCase = false)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;
        if (strict && left.GetType() != right.GetType()) return false;

        return TryCompareContainers(left, right, strict, ignoreCase, out var containerEqual)
            ? containerEqual
            : ScalarsEqual(left, right, strict, ignoreCase);
    }

    private static bool TryCompareContainers(object left, object right, bool strict, bool ignoreCase, out bool equal)
    {
        var leftIsDict = TryAsDictionary(left, out var leftDict);
        var rightIsDict = TryAsDictionary(right, out var rightDict);
        if (leftIsDict || rightIsDict)
        {
            equal = leftIsDict && rightIsDict && DictionariesEqual(leftDict!, rightDict!, strict, ignoreCase);
            return true;
        }

        var leftIsSeq = IsSequence(left);
        var rightIsSeq = IsSequence(right);
        if (leftIsSeq || rightIsSeq)
        {
            equal = leftIsSeq && rightIsSeq && SequencesEqual((IEnumerable)left, (IEnumerable)right, strict, ignoreCase);
            return true;
        }

        equal = false;
        return false;
    }

    public static int ComputeHashCode(object? value, bool strict = false, bool ignoreCase = false)
    {
        if (value is null) return 0;

        int contentHash;
        if (TryAsDictionary(value, out var dict))
        {
            contentHash = HashDictionary(dict!, strict, ignoreCase);
        }
        else if (IsSequence(value))
        {
            contentHash = HashSequence((IEnumerable)value, strict, ignoreCase);
        }
        else
        {
            contentHash = HashScalar(value, strict, ignoreCase);
        }

        return strict ? HashCode.Combine(value.GetType(), contentHash) : contentHash;
    }

    private static bool DictionariesEqual(
        IReadOnlyDictionary<string, object?> left,
        IReadOnlyDictionary<string, object?> right,
        bool strict,
        bool ignoreCase)
    {
        if (left.Count != right.Count) return false;
        foreach (var (key, leftValue) in left)
        {
            if (!right.TryGetValue(key, out var rightValue)
                || !AreEqual(leftValue, rightValue, strict, ignoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SequencesEqual(IEnumerable left, IEnumerable right, bool strict, bool ignoreCase)
    {
        var leftEnum = left.GetEnumerator();
        var rightEnum = right.GetEnumerator();
        try
        {
            while (true)
            {
                var leftHas = leftEnum.MoveNext();
                var rightHas = rightEnum.MoveNext();
                if (leftHas != rightHas) return false;
                if (!leftHas) return true;
                if (!AreEqual(leftEnum.Current, rightEnum.Current, strict, ignoreCase)) return false;
            }
        }
        finally
        {
            (leftEnum as IDisposable)?.Dispose();
            (rightEnum as IDisposable)?.Dispose();
        }
    }

    private static bool ScalarsEqual(object left, object right, bool strict, bool ignoreCase)
    {
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (left is string leftStr && right is string rightStr)
        {
            return string.Equals(leftStr, rightStr, comparison);
        }

        if (strict)
        {
            return Equals(left, right);
        }

        if ((RulePattern.IsNumericType(left.GetType()) || RulePattern.IsNumericType(right.GetType()))
            && RulePattern.TryCompareNumbers(left, right, out var order))
        {
            return order == 0;
        }

        if (Equals(left, right)) return true;
        return string.Equals(ToComparableString(left), ToComparableString(right), comparison);
    }

    private static int HashDictionary(IReadOnlyDictionary<string, object?> dict, bool strict, bool ignoreCase)
    {
        var xor = 0;
        foreach (var (key, val) in dict)
        {
            xor ^= HashCode.Combine(StringComparer.Ordinal.GetHashCode(key), ComputeHashCode(val, strict, ignoreCase));
        }

        return HashCode.Combine(dict.Count, xor);
    }

    private static int HashSequence(IEnumerable sequence, bool strict, bool ignoreCase)
    {
        var hash = new HashCode();
        foreach (var item in sequence)
        {
            hash.Add(ComputeHashCode(item, strict, ignoreCase));
        }

        return hash.ToHashCode();
    }

    private static int HashScalar(object value, bool strict, bool ignoreCase)
    {
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (strict)
        {
            return value is string text ? string.GetHashCode(text, comparison) : value.GetHashCode();
        }

        if (RulePattern.TryToFiniteDouble(value, out var dbl))
        {
            return (dbl == 0.0 ? 0.0 : dbl).GetHashCode();
        }

        return string.GetHashCode(ToComparableString(value), comparison);
    }

    private static bool TryAsDictionary(object value, out IReadOnlyDictionary<string, object?>? dict)
    {
        if (value is IReadOnlyDictionary<string, object?> ro) { dict = ro; return true; }
        if (value is IDictionary<string, object?> rw)
        {
            var copy = new Dictionary<string, object?>(rw.Count, StringComparer.Ordinal);
            foreach (var (k, v) in rw) copy[k] = v;
            dict = copy;
            return true;
        }

        if (value is IDictionary nonGeneric)
        {
            var copy = new Dictionary<string, object?>(nonGeneric.Count, StringComparer.Ordinal);
            foreach (DictionaryEntry entry in nonGeneric) copy[entry.Key?.ToString() ?? string.Empty] = entry.Value;
            dict = copy;
            return true;
        }

        dict = null;
        return false;
    }

    private static bool IsSequence(object value) =>
        value is IEnumerable and not string and not IDictionary
        && value is not IReadOnlyDictionary<string, object?>
        && value is not IDictionary<string, object?>;

    private static string ToComparableString(object value) => value switch
    {
        bool flag => flag ? "true" : "false",
        string text => text,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };
}

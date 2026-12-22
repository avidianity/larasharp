using System.Text;

namespace Larasharp.Framework.Support;

public static class Str
{
    public static string Slug(string value, string separator = "-") => TextCasing.Slug(value, separator);
    public static string Snake(string value, string delimiter = "_") => TextCasing.Snake(value, delimiter);
    public static string Kebab(string value) => TextCasing.Snake(value, "-");
    public static string Studly(string value) => TextCasing.Studly(value);
    public static string Camel(string value) => TextCasing.Camel(value);
    public static string Headline(string value) => TextCasing.Headline(value);

    public static string Squish(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (builder.Length > 0)
                    pendingSpace = true;
            }
            else
            {
                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }
                builder.Append(ch);
            }
        }
        return builder.ToString();
    }

    public static string Limit(string value, int limit = 100, string end = "...")
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(end);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        if (value.Length <= limit)
            return value;

        var count = 0;
        var cutOffset = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (count == limit)
                return string.Concat(value.AsSpan(0, cutOffset).TrimEnd(), end);

            count++;
            cutOffset += rune.Utf16SequenceLength;
        }

        return value;
    }

    public static string Words(string value, int words = 100, string end = "...")
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(end);
        ArgumentOutOfRangeException.ThrowIfNegative(words);

        if (words == 0)
            return string.IsNullOrWhiteSpace(value) ? value : end;

        var count = 0;
        var inWord = false;
        var cutIndex = -1;

        for (var i = 0; i < value.Length; i++)
        {
            var isSpace = char.IsWhiteSpace(value[i]);
            if (!isSpace && !inWord)
            {
                inWord = true;
                count++;
                if (count > words)
                    return string.Concat(value.AsSpan(0, cutIndex).TrimEnd(), end);
            }
            else if (isSpace && inWord)
            {
                inWord = false;
                if (count == words)
                    cutIndex = i;
            }
        }

        return value;
    }

    public static string Mask(string value, char character, int index, int? length = null)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.Length == 0)
            return value;

        var totalRunes = CountRunes(value);
        var start = index < 0 ? totalRunes + index : index;
        var spanLength = length;
        if (start < 0)
        {
            if (spanLength is { } requested)
            {
                requested += start;
                if (requested <= 0)
                    return value;
                spanLength = requested;
            }
            start = 0;
        }

        if (start >= totalRunes)
            return value;

        var maskLength = spanLength is { } explicitLength
            ? Math.Min(Math.Max(explicitLength, 0), totalRunes - start)
            : totalRunes - start;
        if (maskLength == 0)
            return value;

        var (prefixEnd, suffixStart) = FindRuneSliceOffsets(value, start, maskLength);
        return string.Create(
            prefixEnd + maskLength + (value.Length - suffixStart),
            (value, prefixEnd, suffixStart, character, maskLength),
            static (span, state) =>
            {
                state.value.AsSpan(0, state.prefixEnd).CopyTo(span);
                span.Slice(state.prefixEnd, state.maskLength).Fill(state.character);
                state.value.AsSpan(state.suffixStart).CopyTo(span[(state.prefixEnd + state.maskLength)..]);
            });
    }

    private static int CountRunes(string value)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
            count++;
        return count;
    }

    private static (int PrefixEnd, int SuffixStart) FindRuneSliceOffsets(string value, int startRune, int maskRunes)
    {
        var runeIndex = 0;
        var utf16Offset = 0;
        var prefixEnd = 0;
        var endRune = startRune + maskRunes;

        foreach (var rune in value.EnumerateRunes())
        {
            if (runeIndex == startRune)
                prefixEnd = utf16Offset;

            utf16Offset += rune.Utf16SequenceLength;
            runeIndex++;

            if (runeIndex == endRune)
                return (prefixEnd, utf16Offset);
        }

        return (prefixEnd, utf16Offset);
    }

    public static string Before(string value, string search)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(search);

        if (search.Length == 0)
            return value;
        var index = value.IndexOf(search, StringComparison.Ordinal);
        return index < 0 ? value : value[..index];
    }

    public static string BeforeLast(string value, string search)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(search);

        if (search.Length == 0)
            return value;
        var index = value.LastIndexOf(search, StringComparison.Ordinal);
        return index < 0 ? value : value[..index];
    }

    public static string After(string value, string search)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(search);

        if (search.Length == 0)
            return value;
        var index = value.IndexOf(search, StringComparison.Ordinal);
        return index < 0 ? value : value[(index + search.Length)..];
    }

    public static string AfterLast(string value, string search)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(search);

        if (search.Length == 0)
            return value;
        var index = value.LastIndexOf(search, StringComparison.Ordinal);
        return index < 0 ? value : value[(index + search.Length)..];
    }

    public static string Between(string value, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        if (from.Length == 0 || to.Length == 0)
            return value;
        return BeforeLast(After(value, from), to);
    }

    public static string BetweenFirst(string value, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        if (from.Length == 0 || to.Length == 0)
            return value;
        return Before(After(value, from), to);
    }

    public static bool Is(string pattern, string value)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(value);
        return WildcardMatch(pattern.AsSpan(), value.AsSpan());
    }

    public static bool Is(IEnumerable<string> patterns, string value)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(value);
        foreach (var pattern in patterns)
        {
            if (pattern is not null && WildcardMatch(pattern.AsSpan(), value.AsSpan()))
                return true;
        }
        return false;
    }

    public static bool IsUuid(string? value) => TextTokens.IsUuid(value);
    public static bool IsUlid(string? value) => TextTokens.IsUlid(value);
    public static bool IsJson(string? value) => TextTokens.IsJson(value);
    public static bool IsUrl(string? value, params string[] protocols) => TextTokens.IsUrl(value, protocols);
    public static string Random(int length = 16) => TextTokens.Random(length);

    public static string Password(
        int length = 32,
        bool letters = true,
        bool numbers = true,
        bool symbols = true,
        bool spaces = false) =>
        TextTokens.Password(length, letters, numbers, symbols, spaces);

    public static string Uuid() => Guid.NewGuid().ToString("D");

    public static string Uuid7(DateTimeOffset? timestamp = null) =>
        (timestamp is { } instant ? Guid.CreateVersion7(instant) : Guid.CreateVersion7()).ToString("D");

    public static string Ulid(DateTimeOffset? timestamp = null) => TextTokens.Ulid(timestamp);

    private static bool WildcardMatch(ReadOnlySpan<char> pattern, ReadOnlySpan<char> value)
    {
        var p = 0;
        var v = 0;
        var star = -1;
        var match = 0;

        while (v < value.Length)
        {
            if (p < pattern.Length && pattern[p] == value[v])
            {
                p++;
                v++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                match = v;
            }
            else if (star >= 0)
            {
                p = star + 1;
                v = ++match;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }
}

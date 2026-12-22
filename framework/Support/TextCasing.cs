using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Support;

internal static class TextCasing
{
    internal static string Slug(string value, string separator)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(separator);

        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var pendingSeparator = false;

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsAsciiLetterOrDigit(ch))
            {
                if (pendingSeparator && builder.Length > 0)
                    builder.Append(separator);
                builder.Append(char.ToLowerInvariant(ch));
                pendingSeparator = false;
            }
            else if (builder.Length > 0)
            {
                pendingSeparator = true;
            }
        }

        return builder.ToString();
    }

    internal static string Snake(string value, string delimiter)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(delimiter);

        var words = SplitWords(value);
        var builder = new StringBuilder(value.Length + words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0)
                builder.Append(delimiter);
            AppendLower(builder, words[i]);
        }
        return builder.ToString();
    }

    internal static string Studly(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var words = SplitWords(value);
        var builder = new StringBuilder(value.Length);
        foreach (var word in words)
            AppendCapitalized(builder, word);
        return builder.ToString();
    }

    internal static string Camel(string value)
    {
        var studly = Studly(value);
        if (studly.Length == 0)
            return studly;
        return string.Create(studly.Length, studly, static (span, source) =>
        {
            source.AsSpan().CopyTo(span);
            span[0] = char.ToLowerInvariant(span[0]);
        });
    }

    internal static string Headline(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var words = SplitWords(value);
        var builder = new StringBuilder(value.Length + words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0)
                builder.Append(' ');
            AppendCapitalized(builder, words[i]);
        }
        return builder.ToString();
    }

    private static List<string> SplitWords(string value)
    {
        var words = new List<string>();
        var start = -1;

        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (!char.IsLetterOrDigit(ch))
            {
                FlushWord(words, value, ref start, i);
                continue;
            }

            if (start < 0)
            {
                start = i;
                continue;
            }

            if (StartsNewWord(value, i))
            {
                words.Add(value[start..i]);
                start = i;
            }
        }

        FlushWord(words, value, ref start, value.Length);
        return words;
    }

    private static bool StartsNewWord(string value, int index)
    {
        var current = value[index];
        if (!char.IsUpper(current))
            return false;

        var previous = value[index - 1];
        if (char.IsLower(previous) || char.IsDigit(previous))
            return true;

        return char.IsUpper(previous) && index + 1 < value.Length && char.IsLower(value[index + 1]);
    }

    private static void FlushWord(List<string> words, string value, ref int start, int end)
    {
        if (start < 0)
            return;
        words.Add(value[start..end]);
        start = -1;
    }

    private static void AppendLower(StringBuilder builder, string word)
    {
        foreach (var ch in word)
            builder.Append(char.ToLowerInvariant(ch));
    }

    private static void AppendCapitalized(StringBuilder builder, string word)
    {
        builder.Append(char.ToUpperInvariant(word[0]));
        for (var i = 1; i < word.Length; i++)
            builder.Append(char.ToLowerInvariant(word[i]));
    }
}

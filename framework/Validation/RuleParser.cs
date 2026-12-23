using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Parses Laravel pipe-delimited validation rule strings into structured <see cref="ParsedRule"/> tokens,
/// preserving <c>|</c> and <c>,</c> inside <c>regex:</c>/<c>not_regex:</c> patterns and quoted parameters.
/// </summary>
public static class RuleParser
{
    private static readonly char[] RegexDelimiters = ['/', '#', '~', '%', '!', '@'];

    /// <summary>Parses <paramref name="ruleString"/> into ordered <see cref="ParsedRule"/> tokens.</summary>
    public static IReadOnlyList<ParsedRule> Parse(string? ruleString)
    {
        if (string.IsNullOrWhiteSpace(ruleString))
        {
            return [];
        }

        var segments = SplitSegments(ruleString);
        var result = new List<ParsedRule>(segments.Count);
        foreach (var segment in segments)
        {
            if (ParseSegment(segment) is { } parsed)
            {
                result.Add(parsed);
            }
        }

        return result;
    }

    private static List<string> SplitSegments(string input)
    {
        var segments = new List<string>();
        var start = 0;
        var index = 0;
        var atParamStart = false;
        while (index < input.Length)
        {
            if (TrySkipRegexSegment(input, start, ref index))
            {
                atParamStart = false;
                continue;
            }

            if (atParamStart && TrySkipQuoted(input, ref index))
            {
                atParamStart = false;
                continue;
            }

            if (input[index] == '\\' && index + 1 < input.Length && input[index + 1] == '|')
            {
                index += 2;
                atParamStart = false;
                continue;
            }

            atParamStart = AdvanceSeparator(input, index, ref start, segments, atParamStart);
            index++;
        }

        segments.Add(input[start..]);
        return segments;
    }

    private static bool AdvanceSeparator(string input, int index, ref int start, List<string> segments, bool atParamStart)
    {
        var ch = input[index];
        if (ch == '|')
        {
            segments.Add(input[start..index]);
            start = index + 1;
            return false;
        }

        return ch is ':' or ',' || (atParamStart && char.IsWhiteSpace(ch));
    }

    private static bool TrySkipRegexSegment(string input, int segmentStart, ref int index)
    {
        if (input[index] != ':' || index + 1 >= input.Length)
        {
            return false;
        }

        if (!IsRegexRule(input[segmentStart..index].Trim()))
        {
            return false;
        }

        var cursor = index + 1;
        while (cursor < input.Length && char.IsWhiteSpace(input[cursor]))
        {
            cursor++;
        }

        if (cursor >= input.Length)
        {
            index = input.Length;
            return true;
        }

        var delimiter = input[cursor];
        index = RegexDelimiters.Contains(delimiter)
            ? ScanDelimitedRegex(input, cursor + 1, delimiter)
            : input.Length;
        return true;
    }

    private static int ScanDelimitedRegex(string input, int index, char delimiter)
    {
        while (index < input.Length)
        {
            if (input[index] == '\\' && index + 1 < input.Length)
            {
                index += 2;
                continue;
            }

            if (input[index] == delimiter)
            {
                return SkipRegexFlags(input, index + 1);
            }

            index++;
        }

        return index;
    }

    private static int SkipRegexFlags(string input, int index)
    {
        while (index < input.Length && char.IsAsciiLetter(input[index]))
        {
            index++;
        }

        return index;
    }

    private static bool TrySkipQuoted(string input, ref int index)
    {
        var quote = input[index];
        if (quote is not ('"' or '\''))
        {
            return false;
        }

        index = ScanUntilQuote(input, index + 1, quote);
        return true;
    }

    private static int ScanUntilQuote(string input, int index, char quote)
    {
        while (index < input.Length)
        {
            if (input[index] == '\\' && index + 1 < input.Length)
            {
                index += 2;
                continue;
            }

            if (input[index] == quote)
            {
                if (index + 1 < input.Length && input[index + 1] == quote)
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            index++;
        }

        return index;
    }

    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Laravel validation rule names are canonical lowercase ASCII.")]
    private static ParsedRule? ParseSegment(string rawSegment)
    {
        var segment = rawSegment.Trim();
        if (segment.Length == 0)
        {
            return null;
        }

        var colonIndex = segment.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex < 0)
        {
            return new ParsedRule(segment.ToLowerInvariant(), []);
        }

        var name = segment[..colonIndex].Trim().ToLowerInvariant();
        if (name.Length == 0)
        {
            return null;
        }

        var rawParams = segment[(colonIndex + 1)..];
        var parameters = IsRegexRule(name)
            ? (string.IsNullOrWhiteSpace(rawParams) ? [] : [rawParams.Trim()])
            : SplitParameters(rawParams);
        return new ParsedRule(name, parameters);
    }

    private static string[] SplitParameters(string raw)
    {
        if (raw.Length == 0)
        {
            return [];
        }

        var parameters = new List<string>();
        var index = 0;
        while (index <= raw.Length)
        {
            parameters.Add(ReadParameter(raw, ref index));
            if (index >= raw.Length)
            {
                break;
            }

            index++;
        }

        return [.. parameters];
    }

    private static string ReadParameter(string raw, ref int index)
    {
        var buffer = new StringBuilder();
        while (index < raw.Length && char.IsWhiteSpace(raw[index])) index++;
        var wasQuoted = TryReadLeadingQuote(raw, ref index, buffer);
        ReadUnquotedTail(raw, ref index, buffer);
        return wasQuoted ? buffer.ToString() : buffer.ToString().Trim();
    }

    private static bool TryReadLeadingQuote(string raw, ref int index, StringBuilder buffer)
    {
        if (index >= raw.Length || raw[index] is not ('"' or '\'')) return false;
        AppendQuoted(raw, ref index, buffer);
        return true;
    }

    private static void ReadUnquotedTail(string raw, ref int index, StringBuilder buffer)
    {
        while (index < raw.Length && raw[index] != ',')
        {
            if (raw[index] == '\\' && index + 1 < raw.Length && raw[index + 1] is ',' or '|')
            {
                index++;
            }

            buffer.Append(raw[index++]);
        }
    }

    private static void AppendQuoted(string raw, ref int index, StringBuilder buffer)
    {
        var quote = raw[index++];
        while (index < raw.Length)
        {
            if (raw[index] == '\\' && index + 1 < raw.Length)
            {
                buffer.Append(raw[++index]);
                index++;
                continue;
            }

            if (raw[index] == quote)
            {
                if (index + 1 < raw.Length && raw[index + 1] == quote)
                {
                    buffer.Append(quote);
                    index += 2;
                    continue;
                }

                index++;
                return;
            }

            buffer.Append(raw[index++]);
        }
    }

    private static bool IsRegexRule(string name) =>
        name.Equals("regex", StringComparison.OrdinalIgnoreCase)
        || name.Equals("not_regex", StringComparison.OrdinalIgnoreCase);
}

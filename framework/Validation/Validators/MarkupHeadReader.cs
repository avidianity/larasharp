using System.Text;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Streams past leading whitespace, comments, and XML prolog declarations so leading padding cannot hide HTML or SVG markers.</summary>
internal static class MarkupHeadReader
{
    internal static string ReadSignificantHead(IFormFile file, int maxChars)
    {
        using var stream = file.OpenReadStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var pending = new Queue<char>();
        SkipWhitespaceAndComments(reader, pending);
        return ReadChars(reader, pending, maxChars);
    }

    internal static string ReadXmlRootHead(IFormFile file, int maxChars)
    {
        using var stream = file.OpenReadStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var pending = new Queue<char>();
        SkipXmlProlog(reader, pending);
        return ReadChars(reader, pending, maxChars);
    }

    private static void SkipWhitespaceAndComments(StreamReader reader, Queue<char> pending)
    {
        while (true)
        {
            SkipWhitespace(reader, pending);
            if (!TryConsumePrefix(reader, pending, "<!--", ignoreCase: false))
                return;
            if (!SkipUntil(reader, pending, "-->"))
                return;
        }
    }

    private static void SkipXmlProlog(StreamReader reader, Queue<char> pending)
    {
        while (true)
        {
            SkipWhitespaceAndComments(reader, pending);
            if (TryConsumePrefix(reader, pending, "<?", ignoreCase: false))
            {
                if (!SkipUntil(reader, pending, "?>"))
                    return;
                continue;
            }

            if (TryConsumePrefix(reader, pending, "<!DOCTYPE", ignoreCase: true))
            {
                if (!SkipDoctype(reader, pending))
                    return;
                continue;
            }

            return;
        }
    }

    private static bool SkipDoctype(StreamReader reader, Queue<char> pending)
    {
        var depth = 1;
        while (depth > 0)
        {
            if (!TryAdvanceDoctype(reader, pending, ref depth))
                return false;
        }

        return true;
    }

    private static bool TryAdvanceDoctype(StreamReader reader, Queue<char> pending, ref int depth)
    {
        if (TryConsumePrefix(reader, pending, "<!--", ignoreCase: false))
            return SkipUntil(reader, pending, "-->");

        if (TryConsumePrefix(reader, pending, "<?", ignoreCase: false))
            return SkipUntil(reader, pending, "?>");

        if (!TryReadChar(reader, pending, out var ch))
            return false;

        if (ch is '"' or '\'')
            return SkipQuoted(reader, pending, ch);

        if (ch == '<')
            depth++;
        else if (ch == '>')
            depth--;

        return true;
    }

    private static bool SkipQuoted(StreamReader reader, Queue<char> pending, char quote)
    {
        while (TryReadChar(reader, pending, out var ch))
        {
            if (ch == quote)
                return true;
        }

        return false;
    }

    private static void SkipWhitespace(StreamReader reader, Queue<char> pending)
    {
        while (TryPeekChar(reader, pending, out var ch) && (char.IsWhiteSpace(ch) || ch == '\uFEFF'))
            TryReadChar(reader, pending, out _);
    }

    private static bool TryConsumePrefix(StreamReader reader, Queue<char> pending, string prefix, bool ignoreCase)
    {
        if (!EnsureBuffered(reader, pending, prefix.Length))
            return false;

        var index = 0;
        foreach (var ch in pending)
        {
            if (index >= prefix.Length)
                break;
            var expected = prefix[index++];
            var matches = ignoreCase
                ? char.ToUpperInvariant(ch) == char.ToUpperInvariant(expected)
                : ch == expected;
            if (!matches)
                return false;
        }

        for (var i = 0; i < prefix.Length; i++)
            pending.Dequeue();
        return true;
    }

    private static bool SkipUntil(StreamReader reader, Queue<char> pending, string terminator)
    {
        var matched = 0;
        while (TryReadChar(reader, pending, out var ch))
        {
            if (ch == terminator[matched])
            {
                if (++matched == terminator.Length)
                    return true;
                continue;
            }

            if (matched == 2 && ch == terminator[0] && terminator[0] == terminator[1])
                continue;

            matched = ch == terminator[0] ? 1 : 0;
        }

        return false;
    }

    private static string ReadChars(StreamReader reader, Queue<char> pending, int maxChars)
    {
        var builder = new StringBuilder(Math.Min(maxChars, 256));
        while (builder.Length < maxChars && TryReadChar(reader, pending, out var ch))
            builder.Append(ch);
        return builder.ToString();
    }

    private static bool EnsureBuffered(StreamReader reader, Queue<char> pending, int count)
    {
        while (pending.Count < count)
        {
            var next = reader.Read();
            if (next < 0)
                return false;
            pending.Enqueue((char)next);
        }

        return true;
    }

    private static bool TryPeekChar(StreamReader reader, Queue<char> pending, out char ch)
    {
        if (!EnsureBuffered(reader, pending, 1))
        {
            ch = default;
            return false;
        }

        ch = pending.Peek();
        return true;
    }

    private static bool TryReadChar(StreamReader reader, Queue<char> pending, out char ch)
    {
        if (pending.Count > 0)
        {
            ch = pending.Dequeue();
            return true;
        }

        var next = reader.Read();
        if (next < 0)
        {
            ch = default;
            return false;
        }

        ch = (char)next;
        return true;
    }
}

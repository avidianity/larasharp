namespace Larasharp.Framework.Console;

internal static class SignatureTokenizer
{
    internal static (string Name, List<string> Parts) Tokenize(string signature)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(signature);
        var index = SkipWhitespace(signature, 0);
        var nameEnd = ReadNameEnd(signature, index);
        var name = signature[index..nameEnd];
        ValidateName(name, signature);
        var parts = new List<string>();
        index = SkipWhitespace(signature, nameEnd);
        while (index < signature.Length)
        {
            if (signature[index] != '{')
                throw new ArgumentException(signature[index..], nameof(signature));
            var relativeClose = signature.AsSpan(index + 1).IndexOf('}');
            if (relativeClose < 0)
                throw new ArgumentException(signature[index..], nameof(signature));
            var close = index + 1 + relativeClose;
            parts.Add(signature[index..(close + 1)]);
            index = SkipWhitespace(signature, close + 1);
        }
        return (name, parts);
    }

    internal static void ValidateName(string name, string context)
    {
        if (name.Length == 0
            || !char.IsAsciiLetterOrDigit(name[0])
            || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ':' and not '-' and not '_' and not '.'))
        {
            throw new ArgumentException(context, nameof(context));
        }
    }

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        return index;
    }

    private static int ReadNameEnd(string text, int index)
    {
        while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '{')
            index++;
        return index;
    }
}

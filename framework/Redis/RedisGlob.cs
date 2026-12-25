using System.Buffers;
using System.Text;

namespace Larasharp.Framework.Redis;

/// <summary>Escapes text for the glob patterns of <c>SCAN</c> and <c>PSUBSCRIBE</c>.</summary>
internal static class RedisGlob
{
    private static readonly SearchValues<char> MetaChars = SearchValues.Create(['\\', '*', '?', '[', ']']);

    internal static string Escape(string value)
    {
        if (value.Length == 0 || value.AsSpan().IndexOfAny(MetaChars) < 0)
            return value;
        var builder = new StringBuilder(value.Length + 4);
        foreach (var ch in value)
        {
            if (ch is '\\' or '*' or '?' or '[' or ']')
                builder.Append('\\');
            builder.Append(ch);
        }
        return builder.ToString();
    }
}

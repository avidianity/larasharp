namespace Larasharp.Framework.Console;

/// <summary>Formats an untrusted label for one line of console output.</summary>
public static class ConsoleText
{
    public static string SingleLine(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return string.Create(value.Length, value, static (text, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                var c = source[index];
                text[index] = char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c;
            }
        });
    }
}

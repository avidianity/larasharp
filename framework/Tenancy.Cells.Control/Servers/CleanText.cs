using System.Globalization;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>Protects the terminal of the operator from names and messages that a cell chose.</summary>
internal static class CleanText
{
    /// <summary>Shows a replacement character for each one that controls a terminal, hides text, or starts a line.</summary>
    internal static string From(string text) => string.Create(text.Length, text, static (target, source) =>
    {
        for (var index = 0; index < source.Length; index++)
        {
            target[index] = char.GetUnicodeCategory(source[index])
                is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                ? '\uFFFD'
                : source[index];
        }
    });
}

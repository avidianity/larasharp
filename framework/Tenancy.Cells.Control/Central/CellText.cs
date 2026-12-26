using System.Globalization;

namespace Larasharp.Framework.Tenancy.Central;

/// <summary>Text that a cell can choose, such as the name of its machine or of a table. The operator sees it in a terminal, and it goes to <c>framework.operations</c>.</summary>
internal static class CellText
{
    /// <summary>Removes everything that could move the cursor, start a new line, or hide something, and cuts a long text.</summary>
    internal static string Clean(string text, int limit = 200) => string.Concat(text.Where(IsVisible).Take(limit));

    private static bool IsVisible(char letter) => char.GetUnicodeCategory(letter) is not (
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate);
}

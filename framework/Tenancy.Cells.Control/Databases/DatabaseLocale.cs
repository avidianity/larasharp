namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Writes the options that give a new database the encoding and sort order of another one.</summary>
internal static class DatabaseLocale
{
    private const int Parts = 6;

    /// <summary>Gets the names for <c>lc_collate</c> and <c>lc_ctype</c>. Every database has them, also when another library sorts.</summary>
    internal static string[] SystemNamesOf(string locale) => locale.Split('|', Parts)[2..4];

    /// <param name="locale">The text of <see cref="DatabaseState.Locale"/>: encoding, provider, collation, character type, locale and rules.</param>
    internal static string Write(string locale)
    {
        var parts = locale.Split('|', Parts);
        var options = $"encoding {Quote(parts[0])} lc_collate {Quote(parts[2])} lc_ctype {Quote(parts[3])}";
        return parts[1] switch
        {
            "i" => $"{options} locale_provider icu icu_locale {Quote(parts[4])}{(parts[5].Length > 0 ? $" icu_rules {Quote(parts[5])}" : "")}",
            "b" => $"{options} locale_provider builtin builtin_locale {Quote(parts[4])}",
            _ => $"{options} locale_provider libc",
        };

        static string Quote(string value) => ServerSession.Literal(value);
    }
}

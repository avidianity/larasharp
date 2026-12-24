using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Keeps the filter of a subquery, CTE or view ahead of a runtime check in the query that reads it. SQLite merges both filters and may run the
/// check first, for example when an index holds its columns. A <c>LIMIT</c> prevents the merge.
/// </summary>
internal sealed partial class SqliteFences
{
    private readonly Dictionary<int, string?> aliases = [];
    private readonly HashSet<int> active = [];

    /// <summary>Marks a query, or a view that needs the given alias once it becomes a subquery.</summary>
    internal string Wrap(string sql, int slot, bool isRelation = false, string? alias = null)
    {
        aliases[slot] = isRelation ? alias ?? string.Empty : null;
        return string.Create(CultureInfo.InvariantCulture, $"\u0003{slot}\u0003{sql}\u0004{slot}\u0004");
    }

    internal void Activate(IEnumerable<int> slots) => active.UnionWith(slots);

    /// <summary>Writes the fences that a check needs, with the conditions that can already run inside, and removes the other marks.</summary>
    internal string Resolve(string sql, Func<int, IEnumerable<string>> findConditions)
    {
        sql = Start().Replace(sql, m => ReadSlot(m) is var slot && active.Contains(slot)
            ? aliases[slot] is null ? "SELECT * FROM (" : "(SELECT * FROM "
            : string.Empty);
        sql = End().Replace(sql, m => ReadSlot(m) is var slot && active.Contains(slot) ? Close(aliases[slot], findConditions(slot)) : string.Empty);
        aliases.Clear();
        active.Clear();
        return sql;
    }

    private static string Close(string? alias, IEnumerable<string> conditions)
    {
        var where = string.Join(" AND ", conditions);
        var filter = where.Length == 0 ? " LIMIT -1" : $" WHERE {where} LIMIT -1";
        if (alias is null)
            return ")" + filter;
        return alias.Length == 0 ? filter + ")" : $"{filter}) AS {SqliteIdentifierHelper.QuoteIdentifier(alias)}";
    }

    private static int ReadSlot(Match match) => int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture);

    [GeneratedRegex("\u0003([0-9]+)\u0003", RegexOptions.CultureInvariant)]
    private static partial Regex Start();

    [GeneratedRegex("\u0004([0-9]+)\u0004", RegexOptions.CultureInvariant)]
    private static partial Regex End();
}

using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Replicates PostgreSQL's 63-byte default naming (<c>makeObjectName</c>) and collision suffixes for unnamed constraints and indexes.</summary>
internal static class SqlitePostgresNaming
{
    private const int MaxIdentifierBytes = 63;

    internal static string MakeUniqueName(
        string tableName,
        string? columnPart,
        string label,
        Func<string, bool> exists)
    {
        var candidate = MakeObjectName(tableName, columnPart, label);
        if (!exists(candidate))
            return candidate;

        var counter = 1;
        while (true)
        {
            var numbered = MakeObjectName(tableName, columnPart, label + counter.ToString(CultureInfo.InvariantCulture));
            if (!exists(numbered))
                return numbered;
            counter++;
        }
    }

    internal static string MakeObjectName(string name1, string? name2, string label)
    {
        var overhead = Encoding.UTF8.GetByteCount(label) + (string.IsNullOrEmpty(name2) ? 1 : 2);
        var available = Math.Max(0, MaxIdentifierBytes - overhead);

        var part1 = name1;
        var part2 = name2 ?? string.Empty;
        var bytes1 = Encoding.UTF8.GetByteCount(part1);
        var bytes2 = Encoding.UTF8.GetByteCount(part2);

        while (bytes1 + bytes2 > available)
        {
            if (bytes1 > bytes2 && part1.Length > 0)
            {
                part1 = TrimLastScalar(part1);
                bytes1 = Encoding.UTF8.GetByteCount(part1);
            }
            else if (part2.Length > 0)
            {
                part2 = TrimLastScalar(part2);
                bytes2 = Encoding.UTF8.GetByteCount(part2);
            }
            else
            {
                break;
            }
        }

        return string.IsNullOrEmpty(name2)
            ? $"{part1}_{label}"
            : $"{part1}_{part2}_{label}";
    }

    private static string TrimLastScalar(string value)
    {
        if (value.Length >= 2 && char.IsLowSurrogate(value[^1]) && char.IsHighSurrogate(value[^2]))
            return value[..^2];
        return value[..^1];
    }
}

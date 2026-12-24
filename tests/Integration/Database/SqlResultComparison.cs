using System.Data.Common;
using System.Globalization;

namespace Larasharp.Tests.Integration.Database;

/// <summary>
/// Formats result cells together with their .NET type and compares PostgreSQL rows with SQLite rows.
/// Only the type differences that the documentation names are accepted.
/// </summary>
internal static class SqlResultComparison
{
    private const double RelativeTolerance = 1e-13;

    internal static async Task<(string[] Columns, string[] Rows)> ReadFormattedRowsAsync(DbDataReader reader, CancellationToken ct)
    {
        var columns = new string[reader.FieldCount];
        for (var i = 0; i < reader.FieldCount; i++)
            columns[i] = reader.GetName(i);

        var rows = new List<string>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var cells = new string[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                cells[i] = FormatCell(reader.GetValue(i));
            rows.Add(string.Join('|', cells));
        }
        return (columns, [.. rows]);
    }

    internal static bool SameRows(string[] postgresRows, string[] sqliteRows)
    {
        if (postgresRows.Length != sqliteRows.Length)
            return false;
        for (var i = 0; i < postgresRows.Length; i++)
        {
            if (!SameRow(postgresRows[i], sqliteRows[i]))
                return false;
        }
        return true;
    }

    internal static string FormatCell(object value) =>
        value switch
        {
            DBNull => "<NULL>",
            bool b => b ? "bool:1" : "bool:0",
            byte[] bytes => "blob:" + Convert.ToHexString(bytes),
            _ => FormatNumber(value) ?? "str:" + FormatTemporalOrFallback(value),
        };

    internal static bool SameResult(
        (string[] Columns, string[] Rows, string? Error) postgres,
        (string[] Columns, string[] Rows, string? Error) sqlite) =>
        postgres.Error is null
        && sqlite.Error is null
        && postgres.Columns.SequenceEqual(sqlite.Columns, StringComparer.Ordinal)
        && SameRows(postgres.Rows, sqlite.Rows);

    internal static string Describe((string[] Columns, string[] Rows, string? Error) result) =>
        result.Error ?? $"({string.Join(", ", result.Columns)}) {string.Join("; ", result.Rows)}";

    private static string? FormatNumber(object value) =>
        value switch
        {
            short or int or long => "int:" + Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            decimal m => "dec:" + m.ToString("G29", CultureInfo.InvariantCulture),
            double d => "dbl:" + d.ToString("R", CultureInfo.InvariantCulture),
            float f => "dbl:" + f.ToString("R", CultureInfo.InvariantCulture),
            _ => null,
        };

    private static bool SameRow(string postgresRow, string sqliteRow)
    {
        if (string.Equals(postgresRow, sqliteRow, StringComparison.Ordinal))
            return true;
        var postgresCells = postgresRow.Split('|');
        var sqliteCells = sqliteRow.Split('|');
        return postgresCells.Length == sqliteCells.Length
            && postgresCells.Zip(sqliteCells).All(static pair => SameCell(pair.First, pair.Second));
    }

    private static bool SameCell(string postgresCell, string sqliteCell)
    {
        if (string.Equals(postgresCell, sqliteCell, StringComparison.Ordinal))
            return true;

        var (postgresType, postgresValue) = SplitCell(postgresCell);
        var (sqliteType, sqliteValue) = SplitCell(sqliteCell);
        return (postgresType, sqliteType) switch
        {
            // SQLite stores booleans as 0 and 1.
            ("bool", "int") => string.Equals(postgresValue, sqliteValue, StringComparison.Ordinal),
            // sum(bigint) is numeric in PostgreSQL and a 64-bit integer in SQLite.
            ("dec", "int") => decimal.Parse(postgresValue, CultureInfo.InvariantCulture) == decimal.Parse(sqliteValue, CultureInfo.InvariantCulture),
            // avg(integer) is numeric in PostgreSQL and a double in SQLite.
            ("dec", "dbl") or ("dbl", "dbl") => AreClose(postgresValue, sqliteValue),
            _ => false,
        };
    }

    private static (string Type, string Value) SplitCell(string cell)
    {
        var separator = cell.IndexOf(':', StringComparison.Ordinal);
        return separator < 0 ? (string.Empty, cell) : (cell[..separator], cell[(separator + 1)..]);
    }

    private static bool AreClose(string left, string right)
    {
        var x = double.Parse(left, CultureInfo.InvariantCulture);
        var y = double.Parse(right, CultureInfo.InvariantCulture);
        return Math.Abs(x - y) <= RelativeTolerance * Math.Max(Math.Abs(x), Math.Abs(y));
    }

    private static string FormatTemporalOrFallback(object value) =>
        value switch
        {
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            TimeSpan ts => ts.ToString(@"hh\:mm\:ss\.fffffff", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
            DateTime { Kind: DateTimeKind.Utc } dt => dt.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
            DateTime dt => dt.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
}

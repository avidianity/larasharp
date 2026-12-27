using Larasharp.Framework.Database.Contracts;
using System.Data.Common;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Testing.Leaks;

/// <summary>The rows of every table of one database as text.</summary>
internal sealed class DatabaseSnapshot
{
    private readonly Dictionary<string, string[]> tables = new(StringComparer.Ordinal);

    public static async Task<DatabaseSnapshot> ReadAsync(IDatabaseConnection database, CancellationToken cancellationToken)
    {
        var names = await database.QueryAsync(
            database.Driver.ListTables,
            static row => (Schema: row.GetString(0), Name: row.GetString(1)),
            cancellationToken).ConfigureAwait(false);
        var snapshot = new DatabaseSnapshot();
        foreach (var (schema, name) in names)
        {
            var rows = await database.QueryAsync(database.Driver.ReadAsText(schema, name), ReadRow, cancellationToken).ConfigureAwait(false);
            snapshot.tables[string.Equals(schema, database.Driver.DefaultSchema, StringComparison.Ordinal) ? name : $"{schema}.{name}"] = [.. rows.Order(StringComparer.Ordinal)];
        }

        return snapshot;
    }

    public IEnumerable<string> ChangedSince(DatabaseSnapshot earlier) =>
        tables.Keys.Union(earlier.tables.Keys).Where(name => !RowsOf(name).SequenceEqual(earlier.RowsOf(name), StringComparer.Ordinal));

    public IEnumerable<string> Containing(string text) =>
        tables.Where(table => table.Value.Any(row => row.Contains(text, StringComparison.Ordinal))).Select(static table => table.Key);

    /// <summary>Returns the rows, or one entry that no row equals for a table that does not exist.</summary>
    private string[] RowsOf(string table) => tables.TryGetValue(table, out var rows) ? rows : ["\0"];

    private static string ReadRow(DbDataReader row)
    {
        var text = new StringBuilder();
        for (var column = 0; column < row.FieldCount; column++)
        {
            var value = row.GetValue(column);
            text.Append(value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\n');
        }

        return text.ToString();
    }
}

using Larasharp.Framework.Database;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Reads the facts for the check from the catalog of a database.</summary>
/// <param name="sql">The SQL files of the control tool, on a connection to the checked database.</param>
internal sealed class CatalogReader(EmbeddedSql sql)
{
    internal async Task<DatabaseFacts> ReadAsync(CancellationToken cancellationToken)
    {
        var collations = (await sql.ListAsync(
            "list_collations",
            static row => (Id: row.GetInt64(0), Collation: new ExistingCollation(row.GetString(1), row.GetString(2), row.GetBoolean(3), row.GetBoolean(4))),
            cancellationToken).ConfigureAwait(false)).ToDictionary(static row => row.Id, static row => row.Collation);
        var types = new CatalogTypes(await sql.ListAsync("list_types", ReadType, cancellationToken).ConfigureAwait(false), collations);
        var classes = await sql.ListAsync(
            "list_operator_classes",
            static row => (Name: new ExistingName(row.GetString(0), row.GetString(1), row.GetBoolean(2)), IsDefault: row.GetBoolean(3), IsFromExtension: row.GetBoolean(4)),
            cancellationToken).ConfigureAwait(false);
        return new DatabaseFacts(
            await ReadTablesAsync(types, cancellationToken).ConfigureAwait(false),
            types.All,
            [.. collations.Values],
            [.. classes.Where(static found => found.IsFromExtension).Select(static found => found.Name)],
            await ReadNamesAsync("list_functions", cancellationToken).ConfigureAwait(false),
            await ReadNamesAsync("list_operators", cancellationToken).ConfigureAwait(false),
            [.. classes.Where(static found => found is { IsFromExtension: false, IsDefault: true }).Select(static found => $"{found.Name.Schema}.{found.Name.Name}")],
            await sql.ListAsync("list_casts", static row => row.GetString(0), cancellationToken).ConfigureAwait(false));
    }

    private async Task<IReadOnlyList<ExistingTable>> ReadTablesAsync(CatalogTypes types, CancellationToken cancellationToken)
    {
        var columns = await sql.ListAsync(
            "list_columns",
            static row => (
                Table: (Id: row.GetInt64(0), Schema: row.GetString(1), Name: row.GetString(2), IsVisible: row.GetBoolean(3), IsPartition: row.GetBoolean(4)),
                Name: row.GetString(5),
                Type: row.GetInt64(6),
                Collation: row.GetInt64(7)),
            cancellationToken).ConfigureAwait(false);
        var triggers = (await sql.ListAsync("list_history_triggers", static row => row.GetInt64(0), cancellationToken).ConfigureAwait(false)).ToHashSet();
        var children = (await sql.ListAsync("list_child_tables", static row => (Parent: row.GetInt64(0), Child: row.GetInt64(1)), cancellationToken).ConfigureAwait(false))
            .ToLookup(static pair => pair.Parent, static pair => pair.Child);
        return
        [
            .. columns.GroupBy(static column => column.Table).Select(table => new ExistingTable(
                table.Key.Schema,
                table.Key.Name,
                table.Key.IsVisible,
                table.Key.IsPartition,
                HasHistory(table.Key.Id),
                table.ToDictionary(static column => column.Name, column => types.Of(column.Type, column.Collation), StringComparer.Ordinal))),
        ];

        bool HasHistory(long table) => triggers.Contains(table) && children[table].All(HasHistory);
    }

    private async Task<IReadOnlySet<string>> ReadNamesAsync(string query, CancellationToken cancellationToken)
    {
        var names = await sql.ListAsync(query, static row => (Schema: row.GetString(0), Name: row.GetString(1)), cancellationToken).ConfigureAwait(false);
        return names.SelectMany(static own => (string[])[own.Name, $"{own.Schema}.{own.Name}"]).ToHashSet(StringComparer.Ordinal);
    }

    private static CatalogType ReadType(DbDataReader row) => new(
        row.GetInt64(0),
        new ExistingType(row.GetString(1), row.GetString(2), row.GetBoolean(3), KindOf(row.GetString(1), row.GetString(7), row.GetBoolean(8), row.GetBoolean(9))),
        row.GetInt64(4),
        row.GetInt64(5),
        row.GetInt64(6));

    private static TypeKind KindOf(string schema, string form, bool isOwn, bool isFromExtension) => form switch
    {
        "d" => TypeKind.Other,
        _ when !isOwn && schema == "pg_catalog" => TypeKind.BuiltIn,
        _ when isFromExtension => TypeKind.Extension,
        "e" => TypeKind.Enum,
        _ => TypeKind.Other,
    };
}

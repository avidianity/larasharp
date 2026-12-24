namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>One translated item of a select list. <paramref name="ValueSql"/> is <see langword="null"/> for a column that an earlier <c>*</c> already covers.</summary>
internal sealed record SqliteSelectTarget(string? ValueSql, bool NeedsAlias, SqliteOutputColumn Column)
{
    internal string? Render() =>
        NeedsAlias && ValueSql is not null && Column.Name is { } name
            ? $"{ValueSql} AS {SqliteIdentifierHelper.QuoteIdentifier(name)}"
            : ValueSql;
}

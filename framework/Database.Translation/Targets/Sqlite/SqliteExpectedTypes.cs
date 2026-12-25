using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Gives the combined rows of a set operation or <c>VALUES</c> the column types that the statement around it expects.</summary>
internal static class SqliteExpectedTypes
{
    /// <summary>Accepts an expected type only when the stored value stays the same, because PostgreSQL converts after it removes duplicates and sorts.</summary>
    internal static List<SqliteOutputColumn> ApplyExpectedTypes(
        List<SqliteOutputColumn> columns,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (expectedTypes is null)
            return columns;
        SqlFragment placeholder = "value";
        for (var i = 0; i < columns.Count && i < expectedTypes.Count; i++)
        {
            if (expectedTypes[i] == SqlValueType.Unknown)
                continue;
            var converted = SqliteConversionTable.Convert(
                new TranslatedExpr(placeholder, columns[i].Type), expectedTypes[i], expectedContext, $"{construct} output conversion", context);
            context.RejectIf(!ReferenceEquals(converted.Sql, placeholder), $"{construct} output conversion",
                $"PostgreSQL converts column {(i + 1).ToString(CultureInfo.InvariantCulture)} from '{columns[i].Type}' to '{expectedTypes[i]}' after it combines the rows.",
                "Cast the column to the target type in each query.");
            columns[i] = columns[i] with { Type = converted.Type };
        }
        return columns;
    }
}

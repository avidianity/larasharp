using Larasharp.Framework.Support;
using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Knows which .NET types can hold the values of a PostgreSQL column.</summary>
internal static class PostgresColumns
{
    internal static string? Problem(DbColumn column, Type? expected)
    {
        ArgumentNullException.ThrowIfNull(column);
        var actual = column.DataType ?? typeof(object);
        return expected is null || actual == expected || IsUlid(actual, expected) || IsTime(column.DataTypeName ?? "", actual, expected)
            ? null
            : $"Column '{column.ColumnName}' expected {expected.Name}, got {actual.Name}.";
    }

    private static bool IsUlid(Type actual, Type expected) =>
        (actual == typeof(string) && expected == typeof(Ulid))
        || (actual == typeof(string[]) && (expected == typeof(Ulid[]) || expected == typeof(Ulid?[])));

    private static bool IsTime(string type, Type actual, Type expected)
    {
        if (IsPair(actual, expected, typeof(DateTime), typeof(DateTimeOffset)))
            return Starts("timestamptz") || (Starts("timestamp") && type.EndsWith("with time zone", StringComparison.OrdinalIgnoreCase));
        if (IsPair(actual, expected, typeof(DateTime), typeof(DateOnly)))
            return type.Equals("date", StringComparison.OrdinalIgnoreCase);
        return IsPair(actual, expected, typeof(TimeSpan), typeof(TimeOnly)) && Starts("time");

        bool Starts(string name) => type.StartsWith(name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPair(Type actual, Type expected, Type first, Type second) =>
        (actual == first && expected == second) || (actual == second && expected == first);
}

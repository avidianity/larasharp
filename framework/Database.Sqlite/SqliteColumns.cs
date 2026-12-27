using Larasharp.Framework.Support;
using System.Collections.Frozen;
using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Knows which .NET types can hold the values of a SQLite column.</summary>
internal static class SqliteColumns
{
    private static readonly FrozenSet<Type> IntegerTypes =
        new[] { typeof(int), typeof(short), typeof(byte), typeof(sbyte), typeof(uint), typeof(ushort), typeof(bool) }.ToFrozenSet();

    private static readonly FrozenSet<Type> TextTypes =
        new[] { typeof(Guid), typeof(Ulid), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(decimal), typeof(TimeSpan) }.ToFrozenSet();

    private static readonly FrozenSet<Type> RealTypes = new[] { typeof(float), typeof(decimal) }.ToFrozenSet();

    internal static string? Problem(DbColumn column, Type? expected)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (string.IsNullOrWhiteSpace(column.BaseTableName) || string.IsNullOrWhiteSpace(column.DataTypeName))
            return $"SQLite SchemaOnly metadata does not report a declared type or nullability for column '{column.ColumnName}'.";
        var actual = column.DataType ?? typeof(object);
        return expected is null || actual == expected || CanRead(actual, expected)
            ? null
            : $"Column '{column.ColumnName}' expected {expected.Name}, got {actual.Name}.";
    }

    private static bool CanRead(Type actual, Type expected)
    {
        if (actual == typeof(long))
            return IntegerTypes.Contains(expected) || expected.IsEnum;
        if (actual == typeof(string))
            return TextTypes.Contains(expected);
        return actual == typeof(double) && RealTypes.Contains(expected);
    }
}

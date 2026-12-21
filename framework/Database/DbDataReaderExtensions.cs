using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Typed, reflection-free <see cref="DbDataReader"/> helpers for ordinal and named column reads.</summary>
public static class DbDataReaderExtensions
{
    public static T Get<T>(this DbDataReader reader, int ordinal)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader.GetFieldValue<T>(ordinal);
    }

    public static T Get<T>(this DbDataReader reader, string name)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return reader.GetFieldValue<T>(reader.GetOrdinal(name));
    }

    public static T? GetNullable<T>(this DbDataReader reader, int ordinal) where T : struct
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<T>(ordinal);
    }

    public static T? GetNullable<T>(this DbDataReader reader, string name) where T : struct
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return reader.GetNullable<T>(reader.GetOrdinal(name));
    }

    public static T? GetOrNull<T>(this DbDataReader reader, int ordinal) where T : class
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<T>(ordinal);
    }

    public static T? GetOrNull<T>(this DbDataReader reader, string name) where T : class
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return reader.GetOrNull<T>(reader.GetOrdinal(name));
    }
}

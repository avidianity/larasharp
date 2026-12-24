using Larasharp.Framework.Support;
using System.Data.Common;
using System.Globalization;

namespace Larasharp.Framework.Database;

/// <summary>Typed, reflection-free <see cref="DbDataReader"/> helpers for ordinal and named column reads.</summary>
public static class DbDataReaderExtensions
{
    public static T Get<T>(this DbDataReader reader, int ordinal)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return ReadValue<T>(reader, ordinal);
    }

    public static T Get<T>(this DbDataReader reader, string name)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return ReadValue<T>(reader, reader.GetOrdinal(name));
    }

    public static T? GetNullable<T>(this DbDataReader reader, int ordinal) where T : struct
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader.IsDBNull(ordinal) ? null : ReadValue<T>(reader, ordinal);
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

    private static T ReadValue<T>(DbDataReader reader, int ordinal)
    {
        if (typeof(T) == typeof(Ulid))
            return (T)(object)Ulid.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(Ulid?))
            return reader.IsDBNull(ordinal) ? default! : (T)(object)(Ulid?)Ulid.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(Ulid[]))
            return (T)(object)Array.ConvertAll(reader.GetFieldValue<string[]>(ordinal), static t => Ulid.Parse(t, CultureInfo.InvariantCulture));
        if (typeof(T) == typeof(Ulid?[]))
            return (T)(object)Array.ConvertAll(reader.GetFieldValue<string?[]>(ordinal), static t => t is null ? (Ulid?)null : Ulid.Parse(t, CultureInfo.InvariantCulture));
        return reader.GetFieldValue<T>(ordinal);
    }
}

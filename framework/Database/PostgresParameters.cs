using Larasharp.Framework.Support;
using Npgsql;
using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Gives a value to a parameter in the form that Npgsql accepts.</summary>
internal static class PostgresParameters
{
    internal static void Apply(DbParameter parameter, object? value)
    {
        if (value is not SqlParameter typed)
        {
            parameter.Value = Normalize(value);
            return;
        }

        parameter.Value = KeepsOffset(typed.DataTypeName) ? typed.Value ?? DBNull.Value : Normalize(typed.Value);
        if (typed.DbType is { } dbType)
            parameter.DbType = dbType;
        if (string.IsNullOrWhiteSpace(typed.DataTypeName) || parameter is not NpgsqlParameter npgsql)
            return;
        if (typed.DataTypeName.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            npgsql.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Unknown;
        else
            npgsql.DataTypeName = typed.DataTypeName;
    }

    /// <summary>PostgreSQL stores the offset of a <c>timetz</c> value, while <c>timestamptz</c> accepts only UTC.</summary>
    private static bool KeepsOffset(string? dataTypeName) =>
        dataTypeName is not null
        && (dataTypeName.StartsWith("timetz", StringComparison.OrdinalIgnoreCase)
            || (dataTypeName.StartsWith("time", StringComparison.OrdinalIgnoreCase)
                && !dataTypeName.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase)
                && dataTypeName.Contains("with time zone", StringComparison.OrdinalIgnoreCase)));

    private static object Normalize(object? value) => value switch
    {
        null => DBNull.Value,
        Ulid ulid => ulid.ToString(),
        Ulid[] array => Array.ConvertAll(array, static u => u.ToString()),
        Ulid?[] nullableArray => Array.ConvertAll(nullableArray, static u => u?.ToString()),
        IEnumerable<Ulid> sequence => sequence.Select(static u => u.ToString()).ToArray(),
        IEnumerable<Ulid?> nullableSequence => nullableSequence.Select(static u => u?.ToString()).ToArray(),
        DateTimeOffset time => time.ToUniversalTime(),
        IEnumerable<DateTimeOffset> times => times.Select(static t => t.ToUniversalTime()).ToArray(),
        IEnumerable<DateTimeOffset?> nullableTimes => nullableTimes.Select(static t => t?.ToUniversalTime()).ToArray(),
        _ => value,
    };
}

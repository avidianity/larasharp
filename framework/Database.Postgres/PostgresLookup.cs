using Larasharp.Framework.Database.Contracts;
using Npgsql;
using System.Globalization;

namespace Larasharp.Framework.Database;

/// <summary>
/// Answers a lookup on PostgreSQL. It sends every value as text of an unknown type, so PostgreSQL reads the text with the type of the column.
/// </summary>
internal static class PostgresLookup
{
    internal static async Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(lookup);
        var query = Build(lookup);
        if (DatabaseLookupQuery.HasNul(lookup))
            return false;
        try
        {
            return await DatabaseLookupQuery.RunAsync(connection, query, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (IsUnreadableValue(error))
        {
            // Only a value of the client may be unreadable. A filter comes from the code of the application, so its error must stay visible.
            var isValue = lookup.Filters.Count == 0 && error.SqlState != PostgresErrorCodes.InvalidParameterValue;
            if (isValue || await IsValueUnreadableAsync(connection, lookup, cancellationToken).ConfigureAwait(false))
                return false;
            throw;
        }
    }

    internal static SqlQuery Build(DatabaseLookup lookup) => DatabaseLookupQuery.Build(
        lookup,
        column => SqlQuery.From($"{column} = {Bind(lookup.Value)}"),
        static (column, filter) => filter.Negate
            ? SqlQuery.From($"{column} <> {Bind(filter.Value)}")
            : SqlQuery.From($"{column} = {Bind(filter.Value)}"));

    private static async Task<bool> IsValueUnreadableAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken)
    {
        try
        {
            await DatabaseLookupQuery.RunAsync(connection, Build(lookup with { Filters = [] }), cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (PostgresException error) when (IsUnreadableValue(error))
        {
            return true;
        }
    }

    private static bool IsUnreadableValue(PostgresException error) =>
        error.SqlState is PostgresErrorCodes.InvalidTextRepresentation
            or PostgresErrorCodes.NumericValueOutOfRange
            or PostgresErrorCodes.InvalidDatetimeFormat
            or PostgresErrorCodes.DatetimeFieldOverflow
            or PostgresErrorCodes.InvalidTimeZoneDisplacementValue
            or PostgresErrorCodes.InvalidParameterValue;

    private static SqlQuery Bind(object? value) => SqlQuery.Parameter(Format(value), dbType: null, dataTypeName: "unknown");

    private static string? Format(object? value) => value switch
    {
        null => null,
        bool flag => flag ? "true" : "false",
        Enum name => Convert.ToString(
            Convert.ChangeType(name, Enum.GetUnderlyingType(name.GetType()), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
        DateTime or DateTimeOffset or DateOnly or TimeOnly => ((IFormattable)value).ToString("O", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}

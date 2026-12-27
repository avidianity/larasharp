using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>Answers a lookup on SQLite. A cell can hold any type there, so the query compares a value with every form that the cell can have.</summary>
internal static class SqliteLookup
{
    internal static async Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(lookup);
        var query = Build(lookup);
        return !DatabaseLookupQuery.HasNul(lookup)
            && await DatabaseLookupQuery.RunAsync(connection, query, cancellationToken).ConfigureAwait(false);
    }

    internal static SqlQuery Build(DatabaseLookup lookup) => DatabaseLookupQuery.Build(
        lookup,
        // A timestamp without an offset can mean local time or UTC. A unique value must differ from both.
        column => SqliteLookupComparison.Build(column, lookup.Value, negate: false, allowAmbiguousTimestamp: lookup.IsUnique),
        static (column, filter) => SqliteLookupComparison.Build(column, filter.Value, filter.Negate));
}

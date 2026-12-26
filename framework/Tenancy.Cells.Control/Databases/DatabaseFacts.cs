using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>What a session inside a database says about its size and its sort order.</summary>
/// <param name="Size">The size in bytes.</param>
/// <param name="MadeWithSortVersion">The version of the sort order when the database was made, or null when it has none.</param>
/// <param name="SortVersion">The version that the server has now.</param>
/// <param name="Version">The major version of the server.</param>
/// <param name="Provider">The library that sorts, as one letter.</param>
/// <param name="Locale">The name of the sort order.</param>
internal sealed record DatabaseFacts(long Size, string? MadeWithSortVersion, string? SortVersion, int Version, string Provider, string Locale)
{
    internal static DatabaseFacts Read(DbDataReader reader) => new(
        reader.GetInt64(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetInt32(3),
        reader.GetString(4),
        reader.GetString(5));
}

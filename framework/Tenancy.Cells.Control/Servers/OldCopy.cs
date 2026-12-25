using Larasharp.Framework.Database;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>A database that a finished or reverted move did not need any more.</summary>
/// <param name="Tenant">The short name of the tenant.</param>
/// <param name="Server">The host and port, or null for the server of the central database.</param>
/// <param name="Database">The name.</param>
internal sealed record OldCopy(string Tenant, string? Server, string Database)
{
    internal static Task<List<OldCopy>> ListAsync(EmbeddedSql sql, CancellationToken cancellationToken) => sql.ListAsync(
        "list_old_copies",
        static reader => new OldCopy(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2)),
        cancellationToken);
}

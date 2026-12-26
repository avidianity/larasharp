using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Central;

/// <summary>Finds a connection pooler between the control tool and PostgreSQL.</summary>
internal static class DirectConnection
{
    /// <summary>
    /// A pooler gives one server connection to several clients, so the locks and settings of one would belong to the others too.
    /// It must answer the start of a connection itself, and so it cannot tell the process that will run the queries.
    /// </summary>
    /// <exception cref="TenancyException">There is a pooler. The message is the given one.</exception>
    internal static async Task RequireAsync(NpgsqlConnection connection, EmbeddedSql sql, string message, CancellationToken cancellationToken)
    {
        var backend = await sql.ListAsync("find_backend", static reader => reader.GetInt32(0), cancellationToken).ConfigureAwait(false);
        if (backend.Single() != connection.ProcessID)
            throw new TenancyException(message);
    }
}

using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// The PostgreSQL servers where a cell has its login. That is the server of the central database,
/// and also the one of its tenant databases when this is another one.
/// </summary>
internal sealed class CellServers(IDatabaseManager manager, ControlSettings settings)
{
    /// <summary>Returns null for the server of the central database, so the same server never has two names.</summary>
    internal string? Normalize(string? server) =>
        string.Equals(server, $"{settings.Central.Host}:{settings.Central.Port}", StringComparison.OrdinalIgnoreCase) ? null : server;

    internal static string Describe(string? server) => server is null ? "the central server" : $"server '{server}'";

    /// <summary>Does the same on each server of a cell. The work gets the address of the server, or null for the one of the central database.</summary>
    /// <param name="central">The connection to use for the server of the central database.</param>
    /// <param name="server">The server of the tenant databases of the cell.</param>
    /// <param name="work">The work.</param>
    internal async Task ForEachAsync(EmbeddedSql central, string? server, Func<EmbeddedSql, string?, Task> work)
    {
        await work(central, null).ConfigureAwait(false);
        if (server is null)
            return;
        var connection = manager.CreateConnection(settings.Servers.Open(server) with { MaxPoolSize = 1 });
        await using var lifetime = connection.ConfigureAwait(false);
        await work(ControlSql.On(connection), server).ConfigureAwait(false);
    }
}

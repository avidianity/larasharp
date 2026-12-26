using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// The PostgreSQL servers where a cell has its login. That is the server of the central database,
/// and also the one of its tenant databases when this is another one.
/// </summary>
internal sealed class CellServers(IDatabaseManager manager, ControlSettings settings, ControlDatabase database)
{
    /// <summary>Returns the name in lower case, or null for the server of the central database, so the same server never has two names.</summary>
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "The name of a server is stored in lower case.")]
    internal string? Normalize(string? server) =>
        string.Equals(server, $"{settings.Central.Host}:{settings.Central.Port}", StringComparison.OrdinalIgnoreCase) ? null : server?.ToLowerInvariant();

    internal static string Describe(string? server) => server is null ? "the central server" : $"server '{server}'";

    /// <summary>Does the same on each server of a cell. The work gets the address of the server, or null for the one of the central database.</summary>
    /// <param name="central">The connection to use for the server of the central database.</param>
    /// <param name="server">The server of the tenant databases of the cell.</param>
    /// <param name="work">The work.</param>
    /// <exception cref="TenancyException">The server of the tenant databases does not work, or the control tool has no login for it.</exception>
    internal async Task ForEachAsync(EmbeddedSql central, string? server, Func<EmbeddedSql, string?, Task> work)
    {
        await work(central, null).ConfigureAwait(false);
        if (server is not null)
            await UseAsync(server, sql => work(sql, server)).ConfigureAwait(false);
    }

    /// <summary>Does something on the server of the tenant databases.</summary>
    /// <exception cref="TenancyException">The server does not work, or the control tool has no login for it.</exception>
    internal async Task UseAsync(string server, Func<EmbeddedSql, Task> work)
    {
        try
        {
            await UseAsync(settings.Servers.Open(server), work).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not TenancyException && database.Explain(error) is { } reason)
        {
            throw new TenancyException($"Problem with {Describe(server)}: {reason}", error);
        }
    }

    /// <summary>Does something in one database of a server.</summary>
    internal Task UseDatabaseAsync(string? server, string name, Func<EmbeddedSql, Task> work) => UseAsync(settings.Servers.Open(server, name), work);

    private async Task UseAsync(DatabaseConnectionOptions options, Func<EmbeddedSql, Task> work)
    {
        var connection = manager.CreateConnection(options with { MaxPoolSize = 1 });
        await using var lifetime = connection.ConfigureAwait(false);
        await work(ControlSql.On(connection)).ConfigureAwait(false);
    }
}

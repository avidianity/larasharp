using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Reads the cells and their tenants from the central database, and writes the heartbeat of this process.
/// It has its own connection, so slow queries of the application cannot delay the heartbeat.
/// </summary>
/// <param name="manager">Creates the connection.</param>
/// <param name="central">The settings of the central database.</param>
internal sealed class CellDirectory(IDatabaseManager manager, DatabaseOptions central) : IAsyncDisposable
{
    /// <summary>
    /// The limit in seconds to connect, and again for one query. A dead connection costs both limits and two more seconds.
    /// The next heartbeat then has a new connection, long before <see cref="CellGate.Lease"/> ends.
    /// </summary>
    private const int TimeLimit = 3;
    private readonly Lazy<DatabaseConnection> connection = new(() => manager.CreateConnection(SettingsOf(central)));

    private EmbeddedSql Sql => CellsSql.On(connection.Value.OnWrite());

    public ValueTask DisposeAsync() => connection.IsValueCreated ? connection.Value.DisposeAsync() : ValueTask.CompletedTask;

    internal Task<CellRecord?> FindAsync(string name, CancellationToken cancellationToken) =>
        Sql.FirstAsync("find_cell", static reader => new CellRecord(
            reader.Get<Guid>(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)), cancellationToken, ("name", name));

    /// <summary>Writes the state of this process, and returns the current revision of the routing.</summary>
    /// <param name="cell">The cell of the process, or null for a router.</param>
    /// <param name="process">This process.</param>
    /// <param name="state">What it reports.</param>
    /// <param name="cancellationToken">Stops the query.</param>
    internal async Task<Guid> BeatAsync(Guid? cell, CellProcess process, CellState state, CancellationToken cancellationToken)
    {
        var revisions = await Sql.ListAsync(
            "beat",
            static reader => reader.IsDBNull(0) ? throw NoRouting() : reader.Get<Guid>(0),
            cancellationToken,
            ("id", process.Id),
            ("cell_id", cell),
            ("role", process.Role),
            ("host", process.Host),
            ("version", process.Version),
            ("seen_revision", state.SeenRevision),
            ("busy", state.Busy.ToArray()),
            ("state", state.IsStopping ? "stopping" : "running")).ConfigureAwait(false);
        return revisions.Single();
    }

    /// <summary>Reads the revision and the tenants in one query, so they belong together.</summary>
    internal async Task<CellMap> ReadMapAsync(Guid cell, CancellationToken cancellationToken)
    {
        Dictionary<Guid, TenantAssignment> tenants = [];
        var revisions = await Sql.ListAsync("read_map", reader =>
        {
            if (!reader.IsDBNull(1))
                tenants.Add(reader.Get<Guid>(1), new TenantAssignment(reader.GetString(2), reader.GetBoolean(3)));
            return reader.Get<Guid>(0);
        }, cancellationToken, ("cell_id", cell)).ConfigureAwait(false);
        return revisions is [var revision, ..] ? new CellMap(revision, tenants) : throw NoRouting();
    }

    /// <summary>Reads everything that a router needs in one query, so all rows belong to the same revision.</summary>
    internal Task<List<RouteRow>> ReadRoutesAsync(CancellationToken cancellationToken) => Sql.ListAsync(
        "read_routes",
        static reader => new RouteRow(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.Get<Guid>(1),
            reader.IsDBNull(2) ? null : reader.Get<Guid>(2),
            reader.GetString(3),
            reader.GetBoolean(4),
            reader.GetInt64(5)),
        cancellationToken);

    internal Task RemoveAsync(CellProcess process, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync("delete_instance", cancellationToken, ("id", process.Id));

    /// <summary>Removes processes of the cell, or routers without a cell, that ended long ago without removing themselves.</summary>
    internal Task RemoveLostAsync(Guid? cell, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync("delete_lost_instances", cancellationToken, ("cell_id", cell));

    internal Task<MoveRecord?> FindMoveAsync(Guid id, CancellationToken cancellationToken) =>
        Sql.FirstAsync(
            "find_move",
            static reader => new MoveRecord(reader.Get<Guid>(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)),
            cancellationToken,
            ("id", id));

    private static DatabaseConnectionOptions SettingsOf(DatabaseOptions central)
    {
        var settings = DatabaseConnectionOptions.FromOptions(central, "cells");
        return settings with
        {
            ReadHosts = [],
            ConnectionString = new NpgsqlConnectionStringBuilder(PostgresDatabaseDriver.BuildConnectionString(settings, readOnly: false))
            {
                MaxPoolSize = 1,
                Timeout = TimeLimit,
                CommandTimeout = TimeLimit,
                CancellationTimeout = 1000,
            }.ConnectionString,
        };
    }

    internal static TenancyException NoRouting() =>
        new("Table 'framework.cell_routing' has no row. Restore the central database, or run: insert into framework.cell_routing default values");
}

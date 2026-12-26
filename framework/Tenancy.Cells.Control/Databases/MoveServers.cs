using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>The sessions of one step on both servers. They stay outside the tenant databases, because a session inside blocks a copy.</summary>
internal sealed class MoveServers : IAsyncDisposable
{
    private const int OldestVersion = 17;

    private MoveServers(TenantDatabaseMove move, ServerSession source)
    {
        Move = move;
        Source = source;
        Target = source;
    }

    internal TenantDatabaseMove Move { get; }

    internal ServerSession Source { get; }

    /// <summary>Gets the session on the target server, which is the same session when both databases are on one server.</summary>
    internal ServerSession Target { get; private set; }

    internal bool IsBetweenServers => Source != Target;

    /// <summary>Opens both servers, and ends what an earlier process of the move still does there.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The result owns the session, and disposes it also after a failure.")]
    internal static async Task<MoveServers> OpenAsync(TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        var servers = new MoveServers(move, await OpenServerAsync(move.Source, move.Id, cancellationToken).ConfigureAwait(false));
        try
        {
            await servers.OpenTargetAsync(cancellationToken).ConfigureAwait(false);
            await SessionEnd.TakeOverAsync(servers.Source, move.Id, cancellationToken).ConfigureAwait(false);
            if (servers.IsBetweenServers)
                await SessionEnd.TakeOverAsync(servers.Target, move.Id, cancellationToken).ConfigureAwait(false);
            return servers;
        }
        catch
        {
            await servers.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Opens the server of one database, for a step that must also work when the other server is down.</summary>
    internal static async Task<ServerSession> OpenOneAsync(TenantDatabase database, Guid move, CancellationToken cancellationToken)
    {
        var server = await OpenServerAsync(database, move, cancellationToken).ConfigureAwait(false);
        try
        {
            await SessionEnd.TakeOverAsync(server, move, cancellationToken).ConfigureAwait(false);
            return server;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Target.DisposeAsync().ConfigureAwait(false);
        await Source.DisposeAsync().ConfigureAwait(false);
    }

    private async Task OpenTargetAsync(CancellationToken cancellationToken)
    {
        Target = await OpenServerAsync(Move.Target, Move.Id, cancellationToken).ConfigureAwait(false);
        if (!IsOneServer(Move, Source.Server, Target.Server))
            return;
        await Target.DisposeAsync().ConfigureAwait(false);
        Target = Source;
    }

    private static async Task<ServerSession> OpenServerAsync(TenantDatabase database, Guid move, CancellationToken cancellationToken)
    {
        TenantDatabaseName.Validate(database.Name);
        var session = await ServerSession.OpenAsync(database.Server with { Database = ServerSession.Maintenance }, move, cancellationToken).ConfigureAwait(false);
        if (FindRefusal(database, session.Server) is not { } refusal)
            return session;
        await session.DisposeAsync().ConfigureAwait(false);
        throw new TenancyException(refusal);
    }

    /// <summary>Tells why a server cannot take part in a move, or returns null.</summary>
    internal static string? FindRefusal(TenantDatabase database, ServerIdentity server)
    {
        if (server.IsStandby)
            return $"The server '{database.Address}' is a standby, which only reads. Use the address of its primary server.";
        return server.Version < OldestVersion
            ? $"The server '{database.Address}' runs PostgreSQL {server.Version}. A move needs version {OldestVersion} or later."
            : null;
    }

    /// <summary>Tells if both addresses mean one server.</summary>
    /// <exception cref="TenancyException">One server is a physical copy of the other, or the logins differ on one server.</exception>
    internal static bool IsOneServer(TenantDatabaseMove move, ServerIdentity source, ServerIdentity target)
    {
        if (source.System != target.System)
            return false;
        if (source.StartedAt != target.StartedAt)
        {
            throw new TenancyException(
                $"The servers '{move.Source.Address}' and '{move.Target.Address}' have the same system identifier, but they are not one server. " +
                "One is a physical copy of the other, or it just started again. Make the server of the new cell with initdb.");
        }

        return move.Source.Server.Username == move.Target.Server.Username
            ? true
            : throw new TenancyException(
                $"The addresses '{move.Source.Address}' and '{move.Target.Address}' mean one server. Give the control tool the same login for both.");
    }
}

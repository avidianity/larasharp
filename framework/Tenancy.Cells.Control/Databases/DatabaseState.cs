using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>What a server says about one database and the login of its cell.</summary>
/// <param name="Owner">The login that owns the database.</param>
/// <param name="IsOwned">True when the control login itself is the owner.</param>
/// <param name="IsOpen">True when the database accepts connections at all.</param>
/// <param name="ConnectionLimit">The highest number of connections, or -1.</param>
/// <param name="Mark">The comment, which says what moves did with the database.</param>
/// <param name="CanConnect">True when the login may connect, on whatever way it got the right.</param>
/// <param name="CanCreate">True when the login may create schemas.</param>
/// <param name="CanUseTemporary">True when the login may create temporary tables.</param>
/// <param name="Others">The other logins that have rights on the database.</param>
/// <param name="Locale">The encoding and the sort order.</param>
internal sealed record DatabaseState(
    string Owner,
    bool IsOwned,
    bool IsOpen,
    int ConnectionLimit,
    DatabaseMark Mark,
    bool CanConnect,
    bool CanCreate,
    bool CanUseTemporary,
    string Others,
    string Locale)
{
    /// <summary>Gets the rights of the login while the tenant uses the database. The ones of a copy wait in its comment.</summary>
    internal string Rights => DatabaseMark.FindRights(Mark.Current) ?? DatabaseMark.WriteRights(CanCreate, CanUseTemporary);

    /// <summary>Gets a value that tells if the tenant uses the database.</summary>
    internal bool IsInUse => Mark.Current.Length == 0 && IsOpen && CanConnect;

    /// <summary>Gets a value that tells if a normal login may connect to a copy, or would have a right on it.</summary>
    internal bool IsReachable => CanConnect || CanCreate || CanUseTemporary || Others.Length > 0;

    internal static Task<DatabaseState?> FindAsync(ServerSession server, string name, string login, CancellationToken cancellationToken) =>
        server.Sql.FirstAsync("copy_state", Read, cancellationToken, ("name", name), ("login", login));

    /// <exception cref="TenancyException">The database does not exist, or the control login may not change it.</exception>
    internal static async Task<DatabaseState> GetAsync(ServerSession server, TenantDatabase database, CancellationToken cancellationToken)
    {
        var state = await FindAsync(server, database.Name, database.Login, cancellationToken).ConfigureAwait(false)
            ?? throw new TenancyException($"There is no database '{database.Name}' on the server '{database.Address}'.");
        return state.IsOwned
            ? state
            : throw new TenancyException(
                $"Database '{database.Name}' belongs to the login '{CellText.Clean(state.Owner)}'. The control login must own it, or the cell could open it during a move. " +
                $"Run as an administrator: alter database {ServerSession.Quote(database.Name)} owner to {ServerSession.Quote(server.Server.Login)};");
    }

    private static DatabaseState Read(DbDataReader reader) => new(
        reader.GetString(0),
        reader.GetBoolean(1),
        reader.GetBoolean(2),
        reader.GetInt32(3),
        DatabaseMark.Read(reader.GetString(4)),
        reader.GetBoolean(5),
        reader.GetBoolean(6),
        reader.GetBoolean(7),
        reader.GetString(8),
        reader.GetString(9));
}

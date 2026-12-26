using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Contracts;

/// <summary>
/// The steps that bring the database of one tenant to another cell. No step reads or writes the central database.
/// <para>
/// The order is: <see cref="InspectAsync"/>, <see cref="FenceAsync"/>, <see cref="CopyAsync"/>, <see cref="CheckAsync"/>, <see cref="PrepareAsync"/>,
/// the switch in the central database, <see cref="KeepAsync"/>, and later <see cref="DropSourceAsync"/>.
/// Before the switch, <see cref="UndoAsync"/> goes back from every point.
/// From the switch until the end of <see cref="KeepAsync"/>, no cell can connect, so the tenant is down.
/// From there the caller only goes forward, and repeats <see cref="KeepAsync"/> until it succeeds.
/// </para>
/// Each step looks at the real databases first, so it can run again after a kill at any point.
/// A step first ends all sessions that an earlier process still has for the same move.
/// Each attempt of a move needs a new id, also after the operator cancelled one and starts the same operation again.
/// Every refusal is a <see cref="TenancyException"/> whose message is safe to show.
/// A server that does not answer gives an <c>NpgsqlException</c>, or a <c>SocketException</c> when it closed a connection that just opened.
/// </summary>
internal interface ITenantDatabaseCopy
{
    /// <summary>Checks everything that can be checked while the tenant still works, and changes nothing.</summary>
    Task<DatabaseCopyReport> InspectAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>Checks everything that <see cref="FenceAsync"/> needs while the tenant still works, and changes nothing. It asks only the server of the source.</summary>
    Task CheckFenceAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>
    /// Makes PostgreSQL refuse the source login, ends all sessions, and proves that no session and no prepared transaction remains.
    /// On one server the database is then closed for everybody. Between two servers, <see cref="CopyAsync"/> closes it after the dump.
    /// It refuses a move that was undone, because a late process would close the tenant again and nobody would open it.
    /// </summary>
    Task FenceAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>
    /// Creates the copy, and gives its objects to the target login. This login may not connect yet.
    /// It keeps a finished copy, and starts an unfinished one again.
    /// Between two servers, a temporary login restores the dump, and the step deletes this login at its end.
    /// The login stays after a failure or a kill. Then the next call of this step, <see cref="UndoAsync"/> or <see cref="DropCopyAsync"/> ends its sessions and deletes it.
    /// The restore runs code of the tenant with the rights of the target login, so be careful with a database from a compromised cell.
    /// </summary>
    Task CopyAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>
    /// Compares the closed source with the copy. Call it before <see cref="PrepareAsync"/>, because the preparation may change the copy.
    /// PostgreSQL can print an expression in another way after a restore. Then the copy reads both prints and prints them again, in a transaction that is rolled back.
    /// </summary>
    /// <exception cref="TenancyException">Something differs. The message names it, and the move must go back.</exception>
    Task CheckAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>
    /// Lets the new cell into the copy while <paramref name="prepare"/> runs, for example for <c>cell:prepare</c>.
    /// The target login then has the same rights on the database as the source login had. At the end the step takes them away, ends all sessions, and proves both.
    /// It does this also when the work fails, is cancelled, or passes the limit.
    /// After a kill, the copy stays open until this step runs again, which first closes it, or until <see cref="UndoAsync"/>.
    /// <see cref="KeepAsync"/> accepts such an open copy, so the caller must complete this step before the switch.
    /// So nothing from an earlier attempt can write to the copy after this step.
    /// </summary>
    /// <param name="move">The move, whose copy is complete and checked.</param>
    /// <param name="prepare">The work. It must stand a second run.</param>
    /// <param name="limit">How long the work may take.</param>
    /// <param name="cancellationToken">Stops the work. The step still closes the copy.</param>
    Task PrepareAsync(TenantDatabaseMove move, Func<CancellationToken, Task> prepare, TimeSpan limit, CancellationToken cancellationToken);

    /// <summary>
    /// Makes the copy the database of the tenant. Call it directly after the switch, and before requests go to the new cell.
    /// In one transaction, it gives the target login the rights that the source login had, and removes the mark of the move.
    /// It needs only the server of the copy. <see cref="UndoAsync"/> and <see cref="DropCopyAsync"/> refuse the copy from then on.
    /// </summary>
    Task KeepAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>
    /// Undoes an unfinished move after any step, and also when no step ran: it deletes the copy and the dump, and then opens the source again.
    /// The source login then has the same rights on the database as before the fence.
    /// The source keeps a note for each move that was undone, and <see cref="FenceAsync"/> then refuses these moves. A second call changes nothing.
    /// It refuses a move that is kept, because the tenant can have new rows in the copy.
    /// <para>
    /// This step cannot see the switch. Between the switch and <see cref="KeepAsync"/>, it would delete the database that the tenant uses next.
    /// It would lose no row, because no cell can write to the copy yet.
    /// So the caller must read the central row first. When the tenant is switched, go forward to <see cref="KeepAsync"/>, and never call this.
    /// </para>
    /// </summary>
    Task UndoAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>
    /// Opens the source again for its own login, in one transaction, and ends the move, so <see cref="FenceAsync"/> refuses it from then on.
    /// It does not look at the copy, so delete that one first.
    /// </summary>
    Task OpenAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the copy of a move that goes back.
    /// <para>
    /// This step cannot see the switch. Between the switch and <see cref="KeepAsync"/>, it would delete the database that the tenant uses next.
    /// It would lose no row, because no cell can write to the copy yet.
    /// So the caller must read the central row first. When the tenant is switched, go forward to <see cref="KeepAsync"/>, and never call this.
    /// </para>
    /// </summary>
    Task DropCopyAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>Deletes the source of a finished move. It refuses a database that is open, or that another move closed.</summary>
    Task DropSourceAsync(TenantDatabaseMove move, CancellationToken cancellationToken);

    /// <summary>
    /// Brings everything that the new database revoked or used to the old one, before the old one opens again: tokens, and the access of OAuth. Both databases must be closed.
    /// It refuses a table that is not the one of the framework, because the cell could have added code that runs with the rights of the control login.
    /// </summary>
    /// <param name="finished">The finished move that is undone. Its source is the old database.</param>
    /// <param name="back">The id of the move back, which fenced the new database.</param>
    /// <param name="cancellationToken">Stops the step.</param>
    Task CopyRevocationsAsync(TenantDatabaseMove finished, Guid back, CancellationToken cancellationToken);
}

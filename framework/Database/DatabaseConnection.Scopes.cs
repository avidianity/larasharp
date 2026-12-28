using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

public sealed partial class DatabaseConnection
{
    private DatabaseConnection(DatabaseConnection parent, bool forceWrite, bool shareSticky, Func<bool>? destructiveGuard = null)
    {
        Name = parent.Name;
        Driver = parent.Driver;
        WriteSource = parent.WriteSource;
        ReadSource = parent.ReadSource;
        stickyState = shareSticky ? parent.stickyState : new();
        sticky = parent.sticky;
        this.forceWrite = forceWrite;
        queriesDirectory = parent.queriesDirectory;
        observer = parent.observer;
        destructiveProhibited = destructiveGuard ?? parent.destructiveProhibited;
        ownsSources = destructiveGuard is not null && parent.ownsSources;
    }

    public IDatabaseConnection OnWrite() => forceWrite ? this : new DatabaseConnection(this, forceWrite: true, shareSticky: true);

    /// <summary>
    /// Reads go to the write server after the first write of a connection. A scope counts its own writes, so it does not move the reads of
    /// the other users of the connection. It owns no source, so nobody has to dispose it.
    /// </summary>
    internal static IDatabaseConnection ScopeOf(IDatabaseConnection connection) =>
        connection is DatabaseConnection shared ? shared.CreateScope() : connection;

    /// <summary>Creates an independent transaction and read routing scope over the same sources.</summary>
    public DatabaseConnection CreateScope() => new(this, forceWrite: false, shareSticky: false);

    internal DatabaseConnection WithDestructiveGuard(Func<bool> guard) => new(this, forceWrite, shareSticky: true, guard);
}

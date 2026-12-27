namespace Larasharp.Framework.Database.Contracts;

/// <summary>A driver that can open and create more databases beside the central one, for example one for each tenant.</summary>
public interface IDatabaseServer
{
    /// <summary>
    /// Changes the central settings so that they open another database. Read servers stay only when the database is on the central server,
    /// because no other server has a copy of it.
    /// </summary>
    DatabaseConnectionOptions ForDatabase(DatabaseConnectionOptions central, DatabaseTarget target);

    /// <summary>Creates the database when it is missing. It also succeeds when another process creates the database at the same moment.</summary>
    Task CreateIfMissingAsync(DatabaseConnectionOptions central, DatabaseTarget target, CancellationToken cancellationToken);

    /// <summary>Tells whether an error means that exactly this database does not exist.</summary>
    bool IsMissingDatabase(Exception exception, string database);
}

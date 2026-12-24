namespace Larasharp.Framework.Database.Contracts;

/// <summary>Resolves named database connections, destructive command guards, and query listeners.</summary>
public interface IDatabaseManager : IAsyncDisposable
{
    bool DestructiveCommandsProhibited { get; }

    IDatabaseConnection Connection(string? name = null);

    /// <summary>
    /// Creates a connection that the caller owns and disposes. The manager does not keep it, but its query listeners
    /// and its guard against destructive commands apply.
    /// </summary>
    /// <param name="options">The connection settings.</param>
    /// <param name="directory">The folder that contains <c>queries/&lt;driver&gt;</c>, or null for the folder of the manager.</param>
    DatabaseConnection CreateConnection(DatabaseConnectionOptions options, string? directory = null);

    void ProhibitDestructiveCommands(bool prohibit = true);
    IDisposable Listen(Action<QueryExecuted> listener);
    IDisposable WhenQueryingForLongerThan(TimeSpan threshold, Action<QueryExecuted> listener);
}

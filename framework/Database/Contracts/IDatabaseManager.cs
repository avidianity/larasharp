namespace Larasharp.Framework.Database.Contracts;

/// <summary>Resolves named database connections, destructive command guards, and query listeners.</summary>
public interface IDatabaseManager : IAsyncDisposable
{
    bool DestructiveCommandsProhibited { get; }

    /// <summary>Gets the settings of the central connection, so that code can derive the settings of another database from them.</summary>
    DatabaseConnectionOptions CentralOptions { get; }

    /// <summary>
    /// Gets a connection by its name. Without a name it is the connection of the current work, which is
    /// <see cref="CentralConnection"/> unless an <see cref="ICurrentConnection"/> service has another one.
    /// </summary>
    /// <param name="name">The name of a registered connection, or null for the connection of the current work.</param>
    IDatabaseConnection Connection(string? name = null);

    /// <summary>Gets the connection of the application configuration, whatever the current work is.</summary>
    IDatabaseConnection CentralConnection();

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

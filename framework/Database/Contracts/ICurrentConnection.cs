namespace Larasharp.Framework.Database.Contracts;

/// <summary>Chooses the connection of <see cref="IDatabaseManager.Connection"/> without a name, for an application with more than one database.</summary>
public interface ICurrentConnection
{
    /// <summary>Finds the connection of the current work.</summary>
    /// <returns>The connection, or null when the current work belongs to the central database.</returns>
    /// <exception cref="InvalidOperationException">The work has its own database, but its connection is not available here.</exception>
    IDatabaseConnection? Find();
}

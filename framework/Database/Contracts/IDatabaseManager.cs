namespace Larasharp.Framework.Database.Contracts;

/// <summary>Resolves named database connections, destructive command guards, and query listeners.</summary>
public interface IDatabaseManager : IAsyncDisposable
{
    bool DestructiveCommandsProhibited { get; }

    IDatabaseConnection Connection(string? name = null);
    void ProhibitDestructiveCommands(bool prohibit = true);
    IDisposable Listen(Action<QueryExecuted> listener);
    IDisposable WhenQueryingForLongerThan(TimeSpan threshold, Action<QueryExecuted> listener);
}

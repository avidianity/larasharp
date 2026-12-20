namespace Larasharp.Framework.Database.Contracts;

/// <summary>Resolves named database connections and manages query observability listeners.</summary>
public interface IDatabaseManager : IAsyncDisposable
{
    IDatabaseConnection Connection(string? name = null);
    IDisposable Listen(Action<QueryExecuted> listener);
    IDisposable WhenQueryingForLongerThan(TimeSpan threshold, Action<QueryExecuted> listener);
}

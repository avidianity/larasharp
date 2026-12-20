using Larasharp.Framework.Database.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Testing;

/// <summary>Records executed database queries for count, failure, and SQL assertions in tests.</summary>
public sealed class DatabaseQueryRecorder : IDisposable
{
    private readonly ConcurrentQueue<QueryExecuted> recorded = new();
    private readonly IDisposable subscription;
    private bool disposed;

    public DatabaseQueryRecorder(IDatabaseManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        subscription = manager.Listen(recorded.Enqueue);
    }

    public IReadOnlyList<QueryExecuted> Queries => [.. recorded];

    public int Count => recorded.Count;

    public IReadOnlyList<QueryExecuted> Failed => recorded.Where(entry => !entry.Succeeded).ToArray();

    public void Clear()
    {
        while (recorded.TryDequeue(out _))
        {
        }
    }

    public void AssertQueryCount(int expected)
    {
        if (recorded.Count != expected)
            throw new InvalidOperationException($"Expected {expected} database queries, but recorded {recorded.Count}.");
    }

    public void AssertNoFailures()
    {
        var failure = recorded.FirstOrDefault(entry => !entry.Succeeded);
        if (failure is not null)
            throw new InvalidOperationException($"Recorded failed query '{failure.Sql}': {failure.Exception?.Message}", failure.Exception);
    }

    public void AssertExecuted(string sqlFragment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqlFragment);
        if (!recorded.Any(entry => entry.Sql.Contains(sqlFragment, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"No recorded database query contained '{sqlFragment}'.");
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        subscription.Dispose();
    }
}

using Larasharp.Framework.Database.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Testing;

/// <summary>Records executed database queries for count, failure, and SQL assertions in tests.</summary>
public sealed class DatabaseQueryRecorder : IDisposable
{
    private readonly ConcurrentQueue<QueryExecuted> recorded = new();
    private readonly IDisposable subscription;
    private int disposed;

    /// <summary>Initializes a new instance of the <see cref="DatabaseQueryRecorder"/> class.</summary>
    public DatabaseQueryRecorder(IDatabaseManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        subscription = manager.Listen(recorded.Enqueue);
    }

    /// <summary>Gets all recorded queries in execution order.</summary>
    public IReadOnlyList<QueryExecuted> Queries => [.. recorded];

    /// <summary>Gets the number of recorded queries.</summary>
    public int Count => recorded.Count;

    /// <summary>Gets all recorded queries that threw an exception.</summary>
    public IReadOnlyList<QueryExecuted> Failed => recorded.Where(entry => !entry.Succeeded).ToArray();

    /// <summary>Clears all recorded queries.</summary>
    public void Clear()
    {
        while (recorded.TryDequeue(out _))
        {
        }
    }

    /// <summary>Throws unless the exact number of queries were recorded.</summary>
    public void AssertQueryCount(int expected)
    {
        var actual = recorded.Count;
        FakeCheck.That(actual == expected, $"Expected {expected} database queries, but recorded {actual}.");
    }

    /// <summary>Throws if any database query was recorded.</summary>
    public void AssertNoQueries()
    {
        var actual = recorded.Count;
        FakeCheck.That(actual == 0, $"Expected no database queries, but recorded {actual}.");
    }

    /// <summary>Throws if any recorded query failed.</summary>
    public void AssertNoFailures()
    {
        var failure = recorded.FirstOrDefault(entry => !entry.Succeeded);
        if (failure is not null)
            throw new InvalidOperationException($"Recorded failed query '{failure.Sql}': {failure.Exception?.Message}", failure.Exception);
    }

    /// <summary>Throws unless at least one recorded query contains the SQL fragment.</summary>
    public void AssertExecuted(string sqlFragment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqlFragment);
        FakeCheck.That(recorded.Any(entry => entry.Sql.Contains(sqlFragment, StringComparison.OrdinalIgnoreCase)),
            $"No recorded database query contained '{sqlFragment}'.");
    }

    /// <summary>Throws if any recorded query contains the SQL fragment.</summary>
    public void AssertNotExecuted(string sqlFragment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqlFragment);
        FakeCheck.That(!recorded.Any(entry => entry.Sql.Contains(sqlFragment, StringComparison.OrdinalIgnoreCase)),
            $"Unexpected database query contained '{sqlFragment}'.");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        subscription.Dispose();
    }
}

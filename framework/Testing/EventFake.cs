using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Framework.Testing;

/// <summary>Records dispatched events instead of running listeners, like Laravel's <c>Event::fake()</c>.</summary>
public sealed class EventFake : IEventDispatcher
{
    private readonly Lock gate = new();
    private readonly List<object> dispatched = [];

    /// <inheritdoc />
    public Task DispatchAsync(object value, CancellationToken cancellationToken)
    {
        lock (gate)
            dispatched.Add(value);
        return Task.CompletedTask;
    }

    /// <summary>Lists dispatched events of a type that match a filter.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="filter">The filter, or null for all.</param>
    /// <returns>The matching events.</returns>
    public IReadOnlyList<T> Dispatched<T>(Func<T, bool>? filter = null)
    {
        lock (gate)
            return [.. dispatched.OfType<T>().Where(filter ?? (_ => true))];
    }

    /// <summary>Throws unless a matching event was dispatched.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="filter">The filter, or null for any.</param>
    public void AssertDispatched<T>(Func<T, bool>? filter = null) =>
        FakeCheck.That(Dispatched(filter).Count > 0, $"Expected {typeof(T).Name} to be dispatched.");

    /// <summary>Throws if a matching event was dispatched.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="filter">The filter, or null for any.</param>
    public void AssertNotDispatched<T>(Func<T, bool>? filter = null) =>
        FakeCheck.That(Dispatched(filter).Count == 0, $"Unexpected {typeof(T).Name} was dispatched.");
}

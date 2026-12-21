namespace Larasharp.Framework.Events.Contracts;

/// <summary>Dispatches events to listeners.</summary>
public interface IEventDispatcher
{
    /// <summary>Awaits inline listeners in order and queues the others.</summary>
    /// <param name="value">The event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when inline listeners are done and queued listeners are dispatched.</returns>
    Task DispatchAsync(object value, CancellationToken cancellationToken);

    /// <summary>Dispatches <paramref name="value"/> only when <paramref name="condition"/> is true.</summary>
    Task DispatchIfAsync(bool condition, object value, CancellationToken cancellationToken) =>
        condition ? DispatchAsync(value, cancellationToken) : Task.CompletedTask;

    /// <summary>Dispatches <paramref name="value"/> only when <paramref name="condition"/> is false.</summary>
    Task DispatchUnlessAsync(bool condition, object value, CancellationToken cancellationToken) =>
        !condition ? DispatchAsync(value, cancellationToken) : Task.CompletedTask;

    /// <summary>Defers matching events until <paramref name="work"/> completes, then dispatches them in order.</summary>
    /// <param name="work">The work to execute while deferring events.</param>
    /// <param name="cancellationToken">A cancellation token for dispatching deferred events.</param>
    /// <param name="events">Event types to defer, or empty to defer all non-inline events.</param>
    /// <returns>A task that completes after deferred events have been dispatched.</returns>
    Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events);

    /// <summary>Defers matching events until <paramref name="work"/> completes, then dispatches them in order.</summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="work">The work to execute while deferring events.</param>
    /// <param name="cancellationToken">A cancellation token for dispatching deferred events.</param>
    /// <param name="events">Event types to defer, or empty to defer all non-inline events.</param>
    /// <returns>The result returned by <paramref name="work"/>.</returns>
    Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events);
}

using Larasharp.Framework.Database;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Framework.Testing;

/// <summary>Records dispatched events instead of running listeners, like Laravel's <c>Event::fake()</c>.</summary>
public sealed class EventFake : IEventDispatcher
{
    private readonly Lock gate = new();
    private readonly EventDeferralScope deferral = new();
    private readonly List<object> dispatched = [];
    private readonly List<Type> included = [];
    private readonly List<Type> excluded = [];
    private readonly IEventDispatcher? inner;
    private readonly bool allowForward;

    /// <summary>Initializes a new instance of the <see cref="EventFake"/> class that fakes every event.</summary>
    public EventFake()
    {
    }

    /// <summary>Initializes a selective fake wrapping an inner dispatcher.</summary>
    /// <param name="inner">The dispatcher that receives non-faked events.</param>
    /// <param name="only">Event types to fake, or empty to fake every event except those excluded.</param>
    public EventFake(IEventDispatcher inner, params Type[] only)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ValidateTypes(only, nameof(only));
        this.inner = inner;
        allowForward = true;
        included.AddRange(only);
    }

    private EventFake(Type[] only, bool allowForward)
    {
        ValidateTypes(only, nameof(only));
        this.allowForward = allowForward;
        included.AddRange(only);
    }

    /// <summary>Creates a fake that intercepts only the specified event types and forwards all others.</summary>
    /// <param name="inner">The dispatcher that receives non-faked events.</param>
    /// <param name="events">The event types to fake.</param>
    /// <returns>The selective fake.</returns>
    public static EventFake Only(IEventDispatcher inner, params Type[] events)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ValidateTypes(events, nameof(events));
        if (events.Length == 0)
            throw new ArgumentException("Specify at least one event type to fake.", nameof(events));
        return new EventFake(inner, events);
    }

    /// <summary>Replaces <see cref="IEventDispatcher"/> in DI with a scope-safe fake that can forward non-faked events.</summary>
    /// <param name="services">The service collection after event registration.</param>
    /// <param name="only">Event types to fake, or empty to fake every event unless excluded with <see cref="Except(Type[])"/>.</param>
    /// <returns>The shared fake recorder.</returns>
    public static EventFake Register(IServiceCollection services, params Type[] only)
    {
        ArgumentNullException.ThrowIfNull(services);
        ValidateTypes(only, nameof(only));
        var fake = new EventFake(only, allowForward: true);
        var existing = services.Where(item => item.ServiceType == typeof(IEventDispatcher) && !item.IsKeyedService).ToArray();
        foreach (var item in existing)
            services.Remove(item);
        services.AddScoped<IEventDispatcher>(provider => new Scoped(fake, provider.GetService<EventDispatcher>()));
        return fake;
    }

    /// <summary>Excludes event types from faking so they dispatch to the real dispatcher.</summary>
    /// <param name="events">The event types to forward instead of faking.</param>
    /// <returns>This fake.</returns>
    public EventFake Except(params Type[] events)
    {
        ValidateTypes(events, nameof(events));
        if (!allowForward)
            throw new InvalidOperationException("Selective event fakes require an inner dispatcher or DI registration.");
        lock (gate)
            excluded.AddRange(events);
        return this;
    }

    /// <inheritdoc />
    public Task DispatchAsync(object value, CancellationToken cancellationToken) =>
        DispatchCoreAsync(value, inner, cancellationToken);

    /// <inheritdoc />
    public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) =>
        deferral.DeferAsync(work, DispatchAsync, events, cancellationToken);

    /// <inheritdoc />
    public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) =>
        deferral.DeferAsync(work, DispatchAsync, events, cancellationToken);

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

    /// <summary>Throws unless matching events were dispatched the exact number of times.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="times">The expected dispatch count.</param>
    /// <param name="filter">The filter, or null for any.</param>
    public void AssertDispatchedTimes<T>(int times, Func<T, bool>? filter = null)
    {
        var count = Dispatched(filter).Count;
        FakeCheck.That(count == times, $"Expected {typeof(T).Name} to be dispatched {times} times, found {count}.");
    }

    /// <summary>Throws if a matching event was dispatched.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="filter">The filter, or null for any.</param>
    public void AssertNotDispatched<T>(Func<T, bool>? filter = null) =>
        FakeCheck.That(Dispatched(filter).Count == 0, $"Unexpected {typeof(T).Name} was dispatched.");

    /// <summary>Throws unless the exact total number of events were recorded by the fake.</summary>
    /// <param name="count">The expected total event count.</param>
    public void AssertDispatchedCount(int count)
    {
        int actual;
        lock (gate)
            actual = dispatched.Count;
        FakeCheck.That(actual == count, $"Expected {count} event(s), found {actual}.");
    }

    /// <summary>Throws if any event was recorded by the fake.</summary>
    public void AssertNothingDispatched()
    {
        int count;
        lock (gate)
            count = dispatched.Count;
        FakeCheck.That(count == 0, $"Expected no events, found {count}.");
    }

    private Task DispatchCoreAsync(object value, IEventDispatcher? target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (deferral.TryCapture(value))
            return Task.CompletedTask;
        var concrete = value.GetType();
        if (!ShouldFake(concrete))
        {
            if (target is null)
                throw new InvalidOperationException("Forwarding events requires resolving IEventDispatcher from DI or providing an inner dispatcher.");
            return target.DispatchAsync(value, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (concrete.IsDefined(typeof(AfterCommitAttribute), true) && DatabaseTransaction.Current is { } transaction)
        {
            transaction.AfterCommit(token =>
            {
                token.ThrowIfCancellationRequested();
                Record(value);
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        }
        Record(value);
        return Task.CompletedTask;
    }

    private bool ShouldFake(Type concrete)
    {
        lock (gate)
        {
            if (excluded.Any(type => type.IsAssignableFrom(concrete)))
                return false;
            return included.Count == 0 || included.Any(type => type.IsAssignableFrom(concrete));
        }
    }

    private void Record(object value)
    {
        lock (gate)
            dispatched.Add(value);
    }

    private static void ValidateTypes(Type[] types, string paramName)
    {
        ArgumentNullException.ThrowIfNull(types, paramName);
        if (types.Any(type => type is null))
            throw new ArgumentException("Event types must not contain null elements.", paramName);
    }

    private sealed class Scoped(EventFake fake, IEventDispatcher? inner) : IEventDispatcher
    {
        public Task DispatchAsync(object value, CancellationToken cancellationToken) =>
            fake.DispatchCoreAsync(value, inner, cancellationToken);

        public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) =>
            fake.deferral.DeferAsync(work, DispatchAsync, events, cancellationToken);

        public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) =>
            fake.deferral.DeferAsync(work, DispatchAsync, events, cancellationToken);
    }
}

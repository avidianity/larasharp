using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.Testing;

/// <summary>Records dispatched events instead of running listeners, like Laravel's <c>Event::fake()</c>.</summary>
public sealed class EventFake : IEventDispatcher
{
    private readonly Lock gate = new();
    private readonly EventDeferralScope deferral = new();
    private readonly AsyncLocal<OverrideMode> modeOverride = new();
    private readonly List<object> dispatched = [];
    private readonly List<Type> included = [];
    private readonly List<Type> excluded = [];
    private readonly IEventDispatcher? inner;
    private EventDispatcher? boundDispatcher;
    private IServiceProvider? boundServices;
    private readonly bool allowForward;
    private readonly bool fakeByDefault;

    /// <summary>Initializes a new instance of the <see cref="EventFake"/> class that fakes every event.</summary>
    public EventFake()
    {
        fakeByDefault = true;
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
        fakeByDefault = true;
        included.AddRange(only);
    }

    private EventFake(Type[] only, bool allowForward, bool fakeByDefault)
    {
        ValidateTypes(only, nameof(only));
        this.allowForward = allowForward;
        this.fakeByDefault = fakeByDefault;
        included.AddRange(only);
    }

    /// <summary>Creates a fake that intercepts only the specified event types and forwards all others.</summary>
    public static EventFake Only(IEventDispatcher inner, params Type[] events)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ValidateTypes(events, nameof(events));
        if (events.Length == 0)
            throw new ArgumentException("Specify at least one event type to fake.", nameof(events));
        return new EventFake(inner, events);
    }

    /// <summary>Replaces <see cref="IEventDispatcher"/> in DI with a scope-safe fake that can forward non-faked events.</summary>
    public static EventFake Register(IServiceCollection services, params Type[] only) =>
        RegisterCore(services, only, fakeByDefault: true);

    /// <summary>Replaces <see cref="IEventDispatcher"/> in DI with a pass-through recorder that fakes only inside <see cref="FakeForAsync(Func{Task})"/>.</summary>
    public static EventFake RegisterScoped(IServiceCollection services, params Type[] only) =>
        RegisterCore(services, only, fakeByDefault: false);

    /// <summary>Excludes event types from faking so they dispatch to the real dispatcher.</summary>
    public EventFake Except(params Type[] events)
    {
        ValidateTypes(events, nameof(events));
        if (!allowForward)
            throw new InvalidOperationException("Selective event fakes require an inner dispatcher or DI registration.");
        lock (gate)
            excluded.AddRange(events);
        return this;
    }

    /// <summary>Clears all recorded events from this fake.</summary>
    public void Reset()
    {
        lock (gate)
            dispatched.Clear();
    }

    /// <summary>Enables faking for the duration of <paramref name="work"/>, like Laravel's <c>Event::fakeFor()</c>.</summary>
    public Task FakeForAsync(Func<Task> work) => RunWithModeAsync(OverrideMode.ForceFake, work);

    /// <summary>Enables faking for the duration of <paramref name="work"/> and returns its result.</summary>
    public Task<TResult> FakeForAsync<TResult>(Func<Task<TResult>> work) => RunWithModeAsync(OverrideMode.ForceFake, work);

    /// <summary>Temporarily forwards all events to the real dispatcher for the duration of <paramref name="work"/>.</summary>
    public Task WithoutFakingAsync(Func<Task> work) => RunWithModeAsync(OverrideMode.BypassFake, work);

    /// <summary>Temporarily forwards all events to the real dispatcher for the duration of <paramref name="work"/> and returns its result.</summary>
    public Task<TResult> WithoutFakingAsync<TResult>(Func<Task<TResult>> work) => RunWithModeAsync(OverrideMode.BypassFake, work);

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
    public IReadOnlyList<T> Dispatched<T>(Func<T, bool>? filter = null)
    {
        lock (gate)
            return [.. dispatched.OfType<T>().Where(filter ?? (_ => true))];
    }

    /// <summary>Throws unless a matching event was dispatched.</summary>
    public void AssertDispatched<T>(Func<T, bool>? filter = null) =>
        FakeCheck.That(Dispatched(filter).Count > 0, $"Expected {typeof(T).Name} to be dispatched.");

    /// <summary>Throws unless a matching event was dispatched exactly once.</summary>
    public void AssertDispatchedOnce<T>(Func<T, bool>? filter = null) =>
        AssertDispatchedTimes(1, filter);

    /// <summary>Throws unless matching events were dispatched the exact number of times.</summary>
    public void AssertDispatchedTimes<T>(int times, Func<T, bool>? filter = null)
    {
        var count = Dispatched(filter).Count;
        FakeCheck.That(count == times, $"Expected {typeof(T).Name} to be dispatched {times} times, found {count}.");
    }

    /// <summary>Throws if a matching event was dispatched.</summary>
    public void AssertNotDispatched<T>(Func<T, bool>? filter = null) =>
        FakeCheck.That(Dispatched(filter).Count == 0, $"Unexpected {typeof(T).Name} was dispatched.");

    /// <summary>Throws unless <typeparamref name="TListener"/> is registered to handle <typeparamref name="TEvent"/>.</summary>
    public void AssertListening<TEvent, TListener>(EventDispatcher? dispatcher = null)
        where TEvent : class
    {
        var entries = ResolveEntries(dispatcher);
        var listening = entries.Any(entry =>
            entry.Event.IsAssignableFrom(typeof(TEvent)) && entry.Listener == typeof(TListener));
        FakeCheck.That(listening, $"Expected {typeof(TListener).Name} to listen for {typeof(TEvent).Name}.");
    }

    internal void Bind(IServiceProvider services) =>
        Volatile.Write(ref boundServices, services);

    private IReadOnlyList<ListenerEntry> ResolveEntries(EventDispatcher? dispatcher)
    {
        var target = dispatcher ?? inner as EventDispatcher ?? Volatile.Read(ref boundDispatcher);
        if (target is not null)
            return target.Entries;
        if (Volatile.Read(ref boundServices) is { } services)
        {
            using var scope = services.CreateScope();
            var resolved = scope.ServiceProvider.GetService<EventDispatcher>();
            if (resolved is not null)
                return resolved.Entries;
        }
        throw new InvalidOperationException("AssertListening requires an EventDispatcher argument or an inner EventDispatcher.");
    }

    /// <summary>Throws unless the exact total number of events were recorded by the fake.</summary>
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

    private static EventFake RegisterCore(IServiceCollection services, Type[] only, bool fakeByDefault)
    {
        ArgumentNullException.ThrowIfNull(services);
        ValidateTypes(only, nameof(only));
        var fake = new EventFake(only, allowForward: true, fakeByDefault);
        var existing = services.Where(item => item.ServiceType == typeof(IEventDispatcher) && !item.IsKeyedService).ToArray();
        foreach (var item in existing)
            services.Remove(item);
        services.AddScoped<IEventDispatcher>(provider =>
        {
            var dispatcher = provider.GetService<EventDispatcher>();
            if (dispatcher is not null)
                Volatile.Write(ref fake.boundDispatcher, dispatcher);
            return new Scoped(fake, dispatcher);
        });
        return fake;
    }

    private Task<bool> RunWithModeAsync(OverrideMode mode, Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return RunWithModeAsync(mode, async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        });
    }

    private async Task<TResult> RunWithModeAsync<TResult>(OverrideMode mode, Func<Task<TResult>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var previous = modeOverride.Value;
        modeOverride.Value = mode;
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            modeOverride.Value = previous;
        }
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
        if (concrete.IsDefined(typeof(AfterCommitAttribute), true) && AmbientTransaction.Current is { } transaction)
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
        var currentMode = modeOverride.Value;
        if (currentMode == OverrideMode.BypassFake)
            return false;
        if (currentMode == OverrideMode.None && !fakeByDefault)
            return false;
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

    private enum OverrideMode
    {
        None,
        ForceFake,
        BypassFake,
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

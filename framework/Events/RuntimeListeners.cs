using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Events;

internal sealed class RuntimeListeners
{
    private readonly Lock gate = new();
    private readonly List<(Type EventType, Func<object, CancellationToken, Task> Handler)> typed = [];
    private readonly List<(string Pattern, Func<string, object, CancellationToken, Task> Handler)> wildcards = [];
    private readonly HashSet<IEventSubscriber> attachedSubscribers = new(ReferenceEqualityComparer.Instance);

    public void AttachSubscribers(IEnumerable<IEventSubscriber> subscribers, EventDispatcher dispatcher)
    {
        List<IEventSubscriber>? toAttach = null;
        lock (gate)
        {
            foreach (var subscriber in subscribers)
            {
                if (attachedSubscribers.Add(subscriber))
                    (toAttach ??= []).Add(subscriber);
            }
        }
        if (toAttach is null)
            return;
        foreach (var subscriber in toAttach)
            subscriber.Subscribe(dispatcher);
    }

    public void AddTyped<TEvent>(Func<TEvent, CancellationToken, Task> handler)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
            typed.Add((typeof(TEvent), (value, token) => handler((TEvent)value, token)));
    }

    public void AddWildcard(string pattern, Func<string, object, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
            wildcards.Add((pattern.Trim(), handler));
    }

    public void RemoveTyped(Type eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        lock (gate)
            typed.RemoveAll(entry => entry.EventType == eventType);
    }

    public void ClearWildcards()
    {
        lock (gate)
            wildcards.Clear();
    }

    public bool HasMatch(Type concrete) => CountMatches(concrete) > 0;

    public int CountMatches(Type concrete)
    {
        var fullName = concrete.FullName ?? concrete.Name;
        lock (gate)
        {
            return typed.Count(entry => entry.EventType.IsAssignableFrom(concrete))
                + wildcards.Count(entry => Matches(entry.Pattern, concrete.Name, fullName));
        }
    }

    public async Task DeliverAsync(Type concrete, object value, CancellationToken cancellationToken)
    {
        var fullName = concrete.FullName ?? concrete.Name;
        Func<object, CancellationToken, Task>[] typedSnapshot;
        Func<string, object, CancellationToken, Task>[] wildcardSnapshot;
        lock (gate)
        {
            typedSnapshot = [.. typed.Where(entry => entry.EventType.IsAssignableFrom(concrete)).Select(entry => entry.Handler)];
            wildcardSnapshot = [.. wildcards.Where(entry => Matches(entry.Pattern, concrete.Name, fullName)).Select(entry => entry.Handler)];
        }
        foreach (var handler in typedSnapshot)
        {
            if (value is IStoppableEvent { IsPropagationStopped: true })
                return;
            cancellationToken.ThrowIfCancellationRequested();
            await handler(value, cancellationToken).ConfigureAwait(false);
        }
        foreach (var handler in wildcardSnapshot)
        {
            if (value is IStoppableEvent { IsPropagationStopped: true })
                return;
            cancellationToken.ThrowIfCancellationRequested();
            await handler(fullName, value, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool Matches(string pattern, string shortName, string fullName) =>
        Str.Is(pattern, shortName) || Str.Is(pattern, fullName);
}

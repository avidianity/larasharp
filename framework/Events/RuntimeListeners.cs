using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Framework.Events;

internal sealed class RuntimeListeners
{
    private readonly Lock gate = new();
    private readonly List<(Type EventType, Func<object, CancellationToken, Task> Handler)> typed = [];
    private readonly List<(string Pattern, Func<string, object, CancellationToken, Task> Handler)> wildcards = [];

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

    public bool HasMatch(Type concrete)
    {
        var fullName = concrete.FullName ?? concrete.Name;
        lock (gate)
        {
            return typed.Any(entry => entry.EventType.IsAssignableFrom(concrete))
                || wildcards.Any(entry => Matches(entry.Pattern, concrete.Name, fullName));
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
        GlobMatches(pattern.AsSpan(), shortName.AsSpan()) || GlobMatches(pattern.AsSpan(), fullName.AsSpan());

    private static bool GlobMatches(ReadOnlySpan<char> pattern, ReadOnlySpan<char> text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == text[t])
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }
        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }
}

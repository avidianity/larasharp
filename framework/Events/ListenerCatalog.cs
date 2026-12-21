using Larasharp.Framework.Queue;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Events;

internal sealed class ListenerCatalog
{
    private static readonly ConditionalWeakTable<JobRegistry, CatalogSlot> Cache = new();
    private readonly ConcurrentDictionary<Type, ListenerEntry[]> matched = new();

    private ListenerCatalog(JobRegistry registry, int version)
    {
        Version = version;
        Entries = registry.Types
            .SelectMany(type => ListenerTypes.EventsOf(type).Select(handled => BuildEntry(type, handled)))
            .OrderBy(entry => entry.Event.FullName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Listener.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    public int Version { get; }

    public ListenerEntry[] Entries { get; }

    public static ListenerCatalog For(JobRegistry registry)
    {
        var slot = Cache.GetValue(registry, static _ => new CatalogSlot());
        return slot.Get(registry);
    }

    public ListenerEntry[] Match(Type concrete) =>
        matched.GetOrAdd(concrete, ResolveMatches);

    private ListenerEntry[] ResolveMatches(Type concrete)
    {
        var candidates = Entries.Where(entry => entry.Event.IsAssignableFrom(concrete)).ToArray();
        if (candidates.Length == 0)
            return [];

        var bestPerListener = new Dictionary<Type, ListenerEntry>(candidates.Length);
        foreach (var group in candidates.GroupBy(entry => entry.Listener))
        {
            var groupEntries = group.ToArray();
            var best = groupEntries
                .OrderByDescending(entry => entry.Event == concrete)
                .ThenByDescending(entry => SpecificityScore(entry.Event, groupEntries))
                .First();
            bestPerListener[group.Key] = best;
        }

        return
        [
            .. candidates
                .Where(entry => ReferenceEquals(entry, bestPerListener[entry.Listener]))
                .OrderByDescending(entry => entry.Event == concrete),
        ];
    }

    private static int SpecificityScore(Type candidate, ListenerEntry[] group) =>
        group.Count(other => other.Event != candidate && other.Event.IsAssignableFrom(candidate));

    private static ListenerEntry BuildEntry(Type listenerType, Type handledEvent)
    {
        var queueOptions = listenerType.GetCustomAttribute<ShouldQueueAttribute>(inherit: false);
        var queued = queueOptions is not null;
        return new ListenerEntry(handledEvent, listenerType, queued)
        {
            AfterCommit = queued ? queueOptions!.AfterCommit : listenerType.IsDefined(typeof(AfterCommitAttribute), true),
            Connection = queueOptions?.Connection,
            Queue = queueOptions?.Queue,
            QueueOptions = queueOptions,
            HasQueuedHooks = queued && ListenerTypes.HasQueuedHooks(listenerType, handledEvent),
        };
    }

    private sealed class CatalogSlot
    {
        private readonly Lock gate = new();
        private ListenerCatalog? current;

        public ListenerCatalog Get(JobRegistry registry)
        {
            var version = registry.Version;
            var snapshot = Volatile.Read(ref current);
            if (snapshot is not null && snapshot.Version == version)
                return snapshot;
            lock (gate)
            {
                version = registry.Version;
                if (current is not null && current.Version == version)
                    return current;
                var rebuilt = new ListenerCatalog(registry, version);
                Volatile.Write(ref current, rebuilt);
                return rebuilt;
            }
        }
    }
}

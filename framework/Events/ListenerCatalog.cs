using Larasharp.Framework.Queue;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Events;

internal sealed class ListenerCatalog
{
    private static readonly ConditionalWeakTable<JobRegistry, ListenerCatalog> Cache = new();
    private readonly ConcurrentDictionary<Type, ListenerEntry[]> matched = new();

    private ListenerCatalog(JobRegistry registry)
    {
        Entries = registry.Types
            .SelectMany(type => ListenerTypes.EventsOf(type).Select(handled => BuildEntry(type, handled)))
            .OrderBy(entry => entry.Event.FullName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Listener.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    public ListenerEntry[] Entries { get; }

    public static ListenerCatalog For(JobRegistry registry) =>
        Cache.GetValue(registry, static key => new ListenerCatalog(key));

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
}

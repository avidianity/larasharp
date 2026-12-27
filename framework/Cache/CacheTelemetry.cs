using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Cache;

internal static class CacheTelemetry
{
    internal const string SourceName = "Larasharp.Cache";

    private static readonly ActivitySource TraceSource = new(SourceName);
    private static readonly Meter Metrics = new(SourceName);
    private static readonly Counter<long> Hits = Metrics.CreateCounter<long>("cache.hits", description: "Cache read hits.");
    private static readonly Counter<long> Misses = Metrics.CreateCounter<long>("cache.misses", description: "Cache read misses.");
    private static readonly Counter<long> Writes = Metrics.CreateCounter<long>("cache.writes", description: "Cache writes.");
    private static readonly Counter<long> Deletes = Metrics.CreateCounter<long>("cache.deletes", description: "Cache deletions.");

    public static Activity? Start(string verb, string scope, bool locks)
    {
        var activity = TraceSource.StartActivity($"cache.{verb}", ActivityKind.Client);
        if (activity is null)
            return null;
        activity.SetTag("cache.operation", verb);
        activity.SetTag("cache.scope", scope);
        activity.SetTag("cache.namespace", locks ? "locks" : "data");
        return activity;
    }

    public static void RecordResult(Activity? activity, string verb, string scope, bool found)
    {
        var tags = new TagList { { "cache.scope", scope }, { "cache.operation", verb } };
        if (verb == "get")
        {
            activity?.SetTag("cache.hit", found);
            (found ? Hits : Misses).Add(1, tags);
            return;
        }
        if (verb is "put" or "increment" || (verb == "add" && found))
        {
            Writes.Add(1, tags);
            return;
        }
        if (verb is "forget" or "clear" or "release")
            Deletes.Add(1, tags);
    }

    public static void RecordError(Activity? activity, Exception error)
    {
        activity?.SetStatus(ActivityStatusCode.Error, error.Message);
        activity?.SetTag("error.type", error.GetType().FullName);
    }
}

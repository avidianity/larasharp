using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation;
using System.Text.Json;

namespace Larasharp.Framework.Testing.Leaks;

/// <summary>Reads what the fakes of an application recorded.</summary>
internal sealed class LeakStores(CacheFake cache, FilesystemFake files, QueueFake queue, BroadcastFake broadcasts)
{
    private const string ScopeMarker = "iso:";
    private const string PathMarker = "~iso/";

    public static LeakStores Find(IServiceProvider services)
    {
        var cache = services.GetService<ICacheDriver>() as CacheFake;
        var files = services.GetService<IFilesystemDriver>() as FilesystemFake;
        var queue = services.GetService<QueueFake>();
        var broadcasts = services.GetService<IBroadcastDriver>() as BroadcastFake;
        if (cache is not null && files is not null && queue is not null && broadcasts is not null)
            return new LeakStores(cache, files, queue, broadcasts);

        string?[] missing =
        [
            cache is null ? nameof(CacheFake) : null,
            files is null ? nameof(FilesystemFake) : null,
            queue is null ? nameof(QueueFake) : null,
            broadcasts is null ? nameof(BroadcastFake) : null,
        ];
        throw new InvalidOperationException(
            $"TenantLeak sees a store only through its fake. Register {string.Join(", ", missing.OfType<string>())} for this test, "
            + "with the Fake methods of TestApplication.Create() or with the Register method of each fake.");
    }

    /// <summary>Lists every recorded use, grouped by store, so a later call can skip the uses of an earlier one.</summary>
    public IReadOnlyList<LeakAccess>[] Read() =>
    [
        [.. cache.History.Select(static entry => FromCache(entry.Operation, entry.Result))],
        [.. files.History.Select(static entry => FromFile(entry.Path, entry.IsWrite, entry.Content))],
        [.. queue.Payloads.Select(static payload => new LeakAccess("job", payload.Job, $"{payload.Id}", Encode(payload.Isolation), IsWrite: true, payload.Data) { NeedsTenant = true })],
        [.. broadcasts.Recorded.SelectMany(static (record, index) => record.Channels.Select(channel =>
            new LeakAccess("broadcast channel", channel, $"{index}:{channel}", Encode(record.IsolationScope), IsWrite: true, Payload(record)) { NeedsTenant = true }))],
    ];

    private static string Payload(BroadcastRecord record) =>
        record.Deliveries.Count == 0
            ? JsonSerializer.Serialize(record.PlainPayload)
            : string.Join('\n', record.Deliveries.Select(static delivery => delivery.DataJson));

    private static LeakAccess FromCache(CacheOperation operation, string? result)
    {
        var isLock = operation.Scope.StartsWith(CacheStore.LocksScopePrefix, StringComparison.Ordinal);
        var isWrite = operation.Verb != CacheVerb.Get && !(operation.Verb == CacheVerb.Add && result is null);
        return new LeakAccess(
            isLock ? "cache lock" : "cache key",
            operation.Verb == CacheVerb.Clear ? "*" : operation.Key,
            $"{operation.Scope}\n{operation.Key}",
            Between(operation.Scope, ScopeMarker, ":"),
            isWrite,
            $"{operation.Value}\n{result}");
    }

    private static LeakAccess FromFile(string path, bool isWrite, string content)
    {
        var scope = path.StartsWith(PathMarker, StringComparison.Ordinal) ? Between(path, PathMarker, "/") : null;
        return new LeakAccess("file", scope is null ? path : path[(PathMarker.Length + scope.Length + 1)..], path, scope, isWrite, content);
    }

    private static string? Encode(string? scope) => scope is null ? null : IsolationKey.Encode(scope);

    /// <summary>Returns the text between a marker and the next separator, or null without one.</summary>
    private static string? Between(string text, string marker, string separator)
    {
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            return null;
        start += marker.Length;
        var end = text.IndexOf(separator, start, StringComparison.Ordinal);
        return end <= start ? null : text[start..end];
    }
}

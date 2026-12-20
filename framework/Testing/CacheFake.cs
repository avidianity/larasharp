using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Testing;

/// <summary>Runs cache operations in memory and records puts and forget requests for assertions.</summary>
public sealed class CacheFake : ICacheDriver
{
    private readonly ArrayCache cache = new();
    private readonly ConcurrentQueue<CacheOperation> requests = new();

    public async Task<string?> ExecuteAsync(CacheOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var result = await cache.ExecuteAsync(operation).ConfigureAwait(false);
        if (operation.Verb is "put" or "forget")
            requests.Enqueue(operation);
        return result;
    }

    /// <summary>Checks that a put wrote the expected value, even if it expired or was removed later.</summary>
    public void AssertPut(string key, string value) =>
        FakeCheck.That(requests.Any(item => item.Verb == "put" && item.Key == key && item.Value == value),
            $"Expected a cache write for '{key}'.");

    public void AssertForgotten(string key) =>
        FakeCheck.That(requests.Any(item => item.Verb == "forget" && item.Key == key),
            $"Expected a cache forget request for '{key}'.");

    public void AssertNothingPut() =>
        FakeCheck.That(!requests.Any(item => item.Verb == "put"), "Unexpected cache write.");
}

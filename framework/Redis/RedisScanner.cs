using System.Runtime.CompilerServices;
using StackExchange.Redis;

namespace Larasharp.Framework.Redis;

internal static class RedisScanner
{
    internal static async IAsyncEnumerable<string> ScanAsync(
        string connectionName,
        int database,
        string keyPrefix,
        IConnectionMultiplexer multiplexer,
        string pattern,
        int pageSize,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);

        var servers = SelectServers(multiplexer);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var prefixedPattern = keyPrefix + pattern;

        using var scope = RedisTelemetry.Start(connectionName, database, "SCAN");
        foreach (var server in servers)
        {
            await foreach (var key in EnumerateServerAsync(server, database, prefixedPattern, pageSize, scope, cancellationToken).ConfigureAwait(false))
            {
                var logical = StripPrefix(key, keyPrefix);
                if (logical is not null && seen.Add(logical))
                    yield return logical;
            }
        }
    }

    private static IServer[] SelectServers(IConnectionMultiplexer multiplexer)
    {
        var connected = multiplexer.GetServers().Where(static server => server.IsConnected).ToArray();
        if (connected.Length == 0)
            throw new InvalidOperationException("No connected Redis servers are available for SCAN.");
        var primaries = connected.Where(static server => !server.IsReplica).ToArray();
        return primaries.Length > 0 ? primaries : connected;
    }

    private static async IAsyncEnumerable<string> EnumerateServerAsync(
        IServer server,
        int database,
        string prefixedPattern,
        int pageSize,
        RedisOperationScope scope,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IAsyncEnumerator<RedisKey> enumerator = server
            .KeysAsync(database: database, pattern: prefixedPattern, pageSize: pageSize)
            .GetAsyncEnumerator(cancellationToken);
        await using (enumerator.ConfigureAwait(false))
        {
            while (true)
            {
                bool moved;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    scope.RecordFailure(ex);
                    throw;
                }

                if (!moved)
                    yield break;

                yield return enumerator.Current.ToString();
            }
        }
    }

    private static string? StripPrefix(string rawKey, string keyPrefix)
    {
        if (keyPrefix.Length == 0)
            return rawKey;
        return rawKey.StartsWith(keyPrefix, StringComparison.Ordinal) ? rawKey[keyPrefix.Length..] : null;
    }
}

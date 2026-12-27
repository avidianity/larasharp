using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Bootstrap.Http;

internal sealed class PostgresThrottleStore(HttpPostgres postgres, TimeProvider time) : IThrottleStore
{
    public async ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(
        string limiter,
        string caller,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await postgres.EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var nowMs = now.ToUnixTimeMilliseconds();
        var resetMs = Math.Max(nowMs + 1, (now + window).ToUnixTimeMilliseconds());
        var rows = await postgres.Sql.ListAsync("http_throttle",
            static reader => (reader.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1))), cancellationToken,
            ("scope", postgres.LimitScope), ("key", Key(limiter, caller)), ("now", nowMs), ("until", resetMs)).ConfigureAwait(false);
        return rows[0];
    }

    public async ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await postgres.EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await postgres.Sql.ExecuteAsync("http_throttle_release", cancellationToken,
            ("scope", postgres.LimitScope), ("key", Key(limiter, caller)), ("now", time.GetUtcNow().ToUnixTimeMilliseconds())).ConfigureAwait(false);
    }

    private static string Key(string limiter, string caller) => HttpRedis.Hash(limiter) + ":" + HttpRedis.Hash(caller);
}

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
        var key = HttpRedis.Hash(limiter) + ":" + HttpRedis.Hash(caller);
        using var command = postgres.CreateCommand("http_throttle", postgres.LimitScope, key, nowMs, resetMs);
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return (reader.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)));
    }
}

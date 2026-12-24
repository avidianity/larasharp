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
        using var command = postgres.CreateCommand("http_throttle", postgres.LimitScope, Key(limiter, caller), nowMs, resetMs);
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return (reader.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)));
    }

    public async ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await postgres.EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        using var command = postgres.CreateCommand(
            "http_throttle_release", postgres.LimitScope, Key(limiter, caller), time.GetUtcNow().ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Key(string limiter, string caller) => HttpRedis.Hash(limiter) + ":" + HttpRedis.Hash(caller);
}

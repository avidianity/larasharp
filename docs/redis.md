# Redis

`Larasharp.Redis` wraps `StackExchange.Redis` with named connections, keyspace prefixing, typed JSON helpers, pub/sub, Lua scripting, pipelining, transactions, non-blocking key scanning, atomic limiters, and zero-dependency `System.Diagnostics` telemetry.

## Configuration and connections

Set `REDIS_CONNECTION` in `.env` (for example `localhost:6379`) to register Redis services automatically through `RedisServiceProvider`.
The provider registers a shared `ConnectionMultiplexer` and `IConnectionMultiplexer`, `IRedisManager`, a scoped default `IRedisConnection`, and a scoped key-prefixed `IDatabase` using the prefix `application:<APP_NAME>:<APP_ENV>:`.
Both `IRedisConnection` and `IDatabase` default to database index `-1`, honoring any `defaultDatabase` specified in `REDIS_CONNECTION`.
When `CACHE_STORE=redis` or `QUEUE_CONNECTION=redis`, it also registers a `redis` health check that reports `Unhealthy` when `PingAsync` fails.

Use `IRedisManager` to manage multiple named connections with independent database indices and key prefixes:

```csharp
manager.AddConnection(new RedisConnectionOptions("analytics", "localhost:6379", Database: 1, KeyPrefix: "analytics:"));

var analytics = manager.Connection("analytics");
var active = manager.Connections();

await manager.PurgeAsync("analytics");
```

`PurgeAsync` drops a cached connection so the next `Connection()` call reconnects cleanly.
It disposes multiplexers owned by `RedisManager` and never disposes externally shared multiplexers.

## Commands, batches, transactions, and scanning

`IRedisConnection` applies `KeyPrefix` consistently across all data commands, channels, Lua `KEYS`, batches, transactions, and `ScanAsync`:

- Strings and JSON: `GetAsync`, `GetJsonAsync<T>`, `MGetAsync`, `SetAsync`, `SetJsonAsync<T>`, `MSetAsync` (with optional `onlyIfAbsent` for `MSETNX`), `IncrementAsync`, `DecrementAsync`.
- Key lifecycle: `DeleteAsync`, `DeleteManyAsync`, `ExistsAsync`, `ExpireAsync`, `PersistAsync`, `TimeToLiveAsync`, `PingAsync`.
- Data structures: hashes (`HashSetAsync`, `HashGetAsync`, `HashGetAllAsync`, `HashDeleteAsync`), lists (`ListPushLeftAsync`, `ListPushRightAsync`, `ListPopLeftAsync`, `ListPopRightAsync`, `ListRangeAsync`), and sets (`SetAddAsync`, `SetRemoveAsync`, `SetContainsAsync`, `SetMembersAsync`).
- Lua scripting: `EvaluateAsync` (`EVAL`) and `EvaluateShaAsync` (`EVALSHA` using a 40-character hex SHA-1 digest).
- Pipelining and transactions: `Pipeline(Action<IBatch>)` and `PipelineAsync<T>(Func<IBatch, Task<T>>)` batch commands into one round-trip, and `TransactionAsync(Action<ITransaction>)` executes `MULTI`/`EXEC` with optional `ITransaction.AddCondition` optimistic checks.
- Scanning: `ScanAsync(pattern, pageSize, cancellationToken)` streams logical unprefixed keys via `SCAN` across primary servers (falling back to connected replicas when no primaries exist) with glob-escaped prefixes and bounded deduplication.

```csharp
await redis.MSetAsync(new Dictionary<string, string> { ["user:1"] = "ada", ["user:2"] = "grace" });
var values = await redis.MGetAsync(["user:1", "user:2", "user:3"]);

var committed = await redis.TransactionAsync(tx =>
{
    tx.AddCondition(Condition.KeyNotExists("lock:order:1"));
    _ = tx.StringSetAsync("lock:order:1", "held", TimeSpan.FromSeconds(30));
});

await foreach (var key in redis.ScanAsync("user:*", pageSize: 100, cancellationToken))
{
    // key is already stripped of KeyPrefix
}
```

## Pub/Sub

Use `PublishAsync`, `SubscribeAsync`, and `PatternSubscribeAsync` for literal and pattern-based messaging:

```csharp
await using var subscription = await redis.PatternSubscribeAsync("orders:*", async (channel, message) =>
{
    // channel is stripped of KeyPrefix (for example "orders:created")
    await HandleAsync(channel, message);
});

await redis.PublishAsync("orders:created", "{\"id\":42}");
```

Subscriptions process messages sequentially in FIFO order, roll back partial multi-channel subscriptions on error, isolate handler exceptions into telemetry without killing the listener, and support re-entrant `DisposeAsync()`.

## Rate and concurrency limiters

Use `Throttle(key)` for fixed-window rate limiting and `Funnel(key)` for concurrency limiting, both backed by atomic Lua scripts:

```csharp
var result = await redis.Throttle("api:export")
    .Allow(10)
    .Every(TimeSpan.FromMinutes(1))
    .Block(TimeSpan.FromSeconds(2))
    .ThenAsync(
        ct => RunExportAsync(ct),
        (timeout, ct) => Task.FromResult(ExportResult.Throttled),
        cancellationToken);

await redis.Funnel("jobs:sync")
    .Limit(2)
    .ReleaseAfter(TimeSpan.FromSeconds(30))
    .Block(TimeSpan.FromSeconds(5))
    .RunAsync(ct => SyncAsync(ct), cancellationToken);
```

If work fails inside `Funnel.RunAsync`, the slot is still released via `ZREM`, and if release also fails both exceptions are preserved in an `AggregateException`.

## Cluster hash-tag safety

In Redis Cluster, multi-key commands and Lua scripts require all keys to hash to the same slot via `{hash_tag}`.
`RedisHashTag` provides `Extract`, `Wrap`, `Tag`, and `ShareSameTag` helpers:

```csharp
var orderKey = RedisHashTag.Tag("order:42", "tenant-7");
var auditKey = RedisHashTag.Tag("audit:42", "tenant-7");
var sameSlot = RedisHashTag.ShareSameTag([orderKey, auditKey]); // true
```

`Throttle` and `Funnel` wrap plain keys in `{key}` automatically, preserve a caller-supplied single `{tag}` (such as `api:{tenant-7}`), and reject malformed or nested braces.

## Telemetry

`Larasharp.Redis` emits traces and metrics using `System.Diagnostics` with no OpenTelemetry package dependency:

- Activity source: `Larasharp.Redis` (`RedisTelemetry.ActivitySourceName`) with client spans (`redis <COMMAND>`) tagged with `db.system`, `db.operation.name`, `db.namespace`, `redis.connection`, and `error.type` on failure.
- Meter: `Larasharp.Redis` (`RedisTelemetry.MeterName`) with `redis.commands` (`{command}`), `redis.errors` (`{error}`), and `redis.duration` (`ms`).

When `Larasharp.Telemetry` is enabled, both `Larasharp.Redis` traces and metrics are collected automatically, because the package [registers its name](telemetry.md#built-in-subscriptions).

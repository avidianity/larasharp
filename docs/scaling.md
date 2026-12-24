# Scaling across multiple servers

Set `APP_MULTI_SERVER=true` in `.env` when running more than one web server, queue worker, or scheduler instance against the same application.
With the default `APP_MULTI_SERVER=false`, single-server development and testing setups behave unchanged.

When `APP_MULTI_SERVER=true`, Larasharp inspects every selected driver and store at startup across web hosts, queue workers, and schedulers.
Any driver or store implementing `ISingleServerOnly` with `IsSingleServerOnly == true` is refused before the process begins serving requests or jobs.
All problems are reported together in a single startup error with their setting name, reason, and fix, and secrets are never printed.
Drivers chosen dynamically by name in application code are not inspected at startup; only the configured default drivers, active pools, and registered stores are checked.
Operator repair commands (`about`, `down`, `up`, `cache:clear`, and `queue:restart`) skip unrelated multi-server refusals so operators can diagnose or recover a cluster, while runtime commands (`serve`, `queue:work`, `schedule:run`, and `schedule:work`) enforce them.

## Recommended configuration

Use a shared cache, shared database, shared filesystem, shared maintenance driver, and fixed signing keys across every node:

```env
APP_MULTI_SERVER=true
APP_KEY=base64:<shared-32-byte-key>
FILESYSTEM_KEY=<shared-64-hex-char-key>

DB_CONNECTION=pgsql
DB_HOST=db.internal
DB_PORT=5432
DB_DATABASE=app
DB_USERNAME=app
DB_PASSWORD=<secret>

CACHE_STORE=redis
REDIS_CONNECTION=redis.internal:6379
MAINTENANCE_DRIVER=cache

QUEUE_CONNECTION=redis
FILESYSTEM_DISK=azure
AZURE_STORAGE_CONNECTION=<secret>
AZURE_STORAGE_CONTAINER=uploads

BROADCAST_CONNECTION=websocket
BROADCAST_WEBSOCKET_SECRET=<secret>
```

If you store files on a shared network filesystem (such as NFS or Azure Files) mounted at `storage/app` on every node, you may keep `FILESYSTEM_DISK=local` and set `FILESYSTEM_SHARED=true`.
`QUEUE_CONNECTION=sync` is also permitted in multi-server deployments as long as `IAtomicStore` is backed by Redis, PostgreSQL, or a custom shared store.

## Compatible drivers

| Subsystem | Multi-server drivers | Refused when `APP_MULTI_SERVER=true` |
| --- | --- | --- |
| Application encryption (`APP_KEY`) | Explicit shared base64 key | Unconfigured / auto-generated key in `local` or `testing` |
| Cache (`CACHE_STORE`) | `redis`, `database` (PostgreSQL), custom shared `ICacheDriver` | `array`, `null`, custom `ISingleServerOnly` |
| Filesystem (`FILESYSTEM_DISK`) | `azure`, `local` with `FILESYSTEM_SHARED=true`, custom shared `IFilesystemDriver` | `array`, `local` without `FILESYSTEM_SHARED=true` |
| Filesystem signing (`FILESYSTEM_KEY`) | Shared 64-character hex key | Auto-generated `change-me` key |
| Database (`DB_CONNECTION`) | `pgsql`, custom shared `IDatabaseDriver` | `sqlite` |
| Maintenance (`MAINTENANCE_DRIVER`) | `cache` (with a shared cache), custom shared `IMaintenanceMode` | `file` |
| HTTP throttling (`IThrottleStore`) | Redis or PostgreSQL store (wired automatically when `CACHE_STORE` is `redis` or `database`), custom shared store | In-memory `MemoryThrottleStore` |
| HTTP idempotency (`IIdempotencyClaimStore`) | Redis or PostgreSQL store (wired automatically when `CACHE_STORE` is `redis` or `database`), custom shared store | In-memory `MemoryIdempotencyClaimStore` |
| Queue & scheduler atomics (`IAtomicStore`) | Redis or PostgreSQL atomic store, custom shared store | In-memory `MemoryAtomicStore` |
| Broadcasting (`BROADCAST_CONNECTION`) | `redis`, `pusher`, `reverb`, `websocket` with Redis backplane (`REDIS_CONNECTION`), `log`, `null` | `array`, `websocket` without a backplane |
| Mail (`MAIL_MAILER`) | `smtp`, `sendgrid`, `log`, `failover` / `roundrobin` of shared transports | `array` (directly or inside `MAIL_FAILOVER_MAILERS` / `MAIL_ROUNDROBIN_MAILERS`) |
| Notifications (`NOTIFICATION_TRANSPORT`, `INotificationStore`) | `log`, custom shared transport and store | `array`, `MemoryNotificationStore` |
| Authentication (`AUTH_GUARD`, `IAuthUserProvider`) | `jwt`, `oauth`, `null`, database-backed `IAuthUserProvider` | `InMemoryUserProvider`, custom `ISingleServerOnly` |

## What each check protects

- **Unconfigured `APP_KEY`**: Prevents each server in `local` or `testing` mode from generating a different random encryption key and failing to decrypt data from other servers.
- **Cache (`array`, `null`)**: Prevents stale per-node caches, broken token revocation, and ineffective distributed locks (`CacheLock` and `RememberAsync`).
- **Filesystem (`array`, unshared `local`)**: Prevents uploads written on one node from returning 404 on another node.
- **Generated `FILESYSTEM_KEY`**: Prevents each process from signing temporary file URLs with a different random key.
- **SQLite (`DB_CONNECTION=sqlite`)**: Prevents split-brain local database files or lock contention across machines.
- **File maintenance mode (`MAINTENANCE_DRIVER=file`)**: Ensures `down` and `up` run on one server apply to every server in the cluster.
- **In-memory HTTP throttle and idempotency stores**: Prevents callers from multiplying rate limits by server count or re-executing non-idempotent requests across nodes.
- **In-memory queue and scheduler atomics (`MemoryAtomicStore`)**: Protects `[UniqueFor]`, `WithoutOverlapping`, `OnOneServer`, job rate limits, `queue:restart`, `schedule:interrupt`, and `--isolated` commands across nodes.
- **WebSocket server without a backplane**: Prevents broadcasts triggered on one server from missing WebSocket clients connected to another server.
- **In-memory mail, notification, broadcast, and user stores**: Prevents test-only memory doubles from silently swallowing state in multi-server deployments.

Custom drivers and stores can opt into the same startup check by implementing `ISingleServerOnly` from `Larasharp.Framework.Foundation.Contracts`.

## Shared maintenance mode

Set `MAINTENANCE_DRIVER=cache` to store maintenance state in the configured cache store under a dedicated `maintenance:<APP_NAME>:<APP_ENV>` scope.
Running `cache:clear` or `CacheStore.ClearAsync()` never deletes maintenance mode state.
Each process caches the observed maintenance state for 1 second, and only one refresh runs at a time.

When a process already has a known state, the request that starts a refresh waits at most 250 ms before serving the known state while the refresh finishes in the background, and every other request arriving during that refresh serves the known state immediately.
When a process has not yet observed any state at startup, requests wait at most 1 second before serving live so a stalled cache cannot hang startup.
If refreshes start failing, `CacheMaintenanceMode` logs one warning stating whether the last known state or live is served, keeps retrying every second without repeating the warning, and logs one information entry when the cache recovers.

Both `file` and `cache` maintenance drivers also apply to the scheduler and queue workers.
During maintenance mode, `schedule:run` and `schedule:work` skip scheduled tasks unless the task is marked with `EvenInMaintenanceMode()`.
Queue workers finish any job already in progress, stop taking new jobs while maintenance mode is active, and resume automatically after `up`, unless started with `queue:work --force` (or `WorkerOptions.Force = true`).

## Single-flight `RememberAsync`

`CacheStore.RememberAsync` coordinates cold-key computations across concurrent callers and servers using an internal lock namespace (`locks::remember:<scope>`) that cannot collide with public `CacheStore.Lock` keys.
Warm hits return after a single cache read with no lock round trip.
Cross-server waiters poll with exponential backoff plus jitter from 25 ms up to 250 ms inside a 5-second wait limit, reducing Redis calls for 1,000 concurrent waiters over 2 seconds from 138,582 (fixed 25 ms polling) to 27,076.
After 5 seconds of waiting, each caller computes the value for itself so a stalled server cannot block callers indefinitely.

If a factory throws, the lock is released immediately, failures are not cached, and waiting callers retry; a factory that always fails causes callers to retry sequentially until they fail themselves or reach the 5-second wait limit.
The caller that runs the factory always awaits its own factory to completion so scoped services and database transactions are never abandoned mid-flight.
Cancellation applies directly to waiting callers; factories that accept a `CancellationToken` can stop themselves promptly when their caller cancels, releasing the lock so a waiting caller computes instead.

## Not covered yet

Multi-server presence channel membership synchronization for the built-in WebSocket server is not covered in this release and will be addressed in part 2.
Until then, use a dedicated Pusher or Reverb service if you require cluster-wide presence member lists across multiple WebSocket nodes.

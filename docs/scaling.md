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
BROADCAST_WEBSOCKET_KEY=<app-key>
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
| Broadcasting (`BROADCAST_CONNECTION`) | `redis`, `pusher`, `reverb`, `websocket` with the `Larasharp.Broadcasting.Redis` package and `REDIS_CONNECTION`, `log`, `null` | `array`, `websocket` without a backplane |
| Mail (`MAIL_MAILER`) | `smtp`, `sendgrid`, `log`, `failover` / `roundrobin` of shared transports | `array` (directly or inside `MAIL_FAILOVER_MAILERS` / `MAIL_ROUNDROBIN_MAILERS`) |
| Notifications (`NOTIFICATION_TRANSPORT`, `INotificationStore`) | `log`, `DatabaseNotificationStore` (PostgreSQL via `Larasharp.Notifications.Database`), custom shared transport and store | `array`, `MemoryNotificationStore`, `DatabaseNotificationStore` on SQLite |
| Authentication (`AUTH_GUARD`, `IAuthUserProvider`) | `jwt`, `oauth`, `null`, database-backed `IAuthUserProvider` | `InMemoryUserProvider`, custom `ISingleServerOnly` |

## What each check protects

- **Unconfigured `APP_KEY`**: Prevents each server in `local` or `testing` mode from generating a different random encryption key and failing to decrypt data from other servers.
- **Cache (`array`, `null`)**: Prevents stale per-node caches, broken token revocation, and ineffective distributed locks (`CacheLock` and `RememberAsync`).
- **Filesystem (`array`, unshared `local`)**: Prevents uploads written on one node from returning 404 on another node.
- **Generated `FILESYSTEM_KEY`**: Prevents each process from signing temporary file URLs with a different random key.
- **SQLite (`DB_CONNECTION=sqlite`)**: Prevents split-brain local database files or lock contention across machines.
- **File maintenance mode (`MAINTENANCE_DRIVER=file`)**: Ensures `down` and `up` run on one server apply to every server in the cluster.
- **In-memory HTTP throttle and idempotency stores**: Prevents callers from multiplying rate limits by server count or re-executing non-idempotent requests across nodes.
- **In-memory queue and scheduler atomics (`MemoryAtomicStore`)** only protect jobs inside one process.
  `--isolated`, scheduled `WithoutOverlapping` and `OnOneServer` refuse this store.
- **WebSocket server without a backplane**: Prevents broadcasts triggered on one server from missing WebSocket clients connected to another server.
- **In-memory mail, notification, broadcast, and user stores**: Prevents test-only memory doubles from silently swallowing state in multi-server deployments.

The databases of [`Larasharp.Tenancy`](tenancy.md) use the driver of the central connection, so the `DB_CONNECTION` check covers them.

Custom drivers and stores can opt into the same startup check by implementing `ISingleServerOnly` from `Larasharp.Framework.Foundation.Contracts`.
A lock store and a queue driver say it with `Reach` instead: `IAtomicStore` must report `StoreReach.Everywhere`, and a queue driver must not report `StoreReach.Machine`.

## Several installations of one application

Two installations with the same `APP_NAME` and `APP_ENV` are one application: they take each other's jobs, and share a cache and maintenance mode.
Give each installation its own `APP_INSTANCE` when they share a database or a Redis server and must stay apart:

```env
APP_NAME=Shop
APP_ENV=production
APP_INSTANCE=cell-a
```

The name has 2 to 31 lowercase letters, digits and hyphens, and starts with a letter.
Every web server, worker and scheduler of one installation uses the same name.
Without `APP_INSTANCE`, every key, queue name and channel name stays as it was.

| Each installation has its own | All installations share |
| --- | --- |
| Jobs and failed jobs, stored as `cell-a:default` | Job batches |
| Cache entries and maintenance mode, under `Shop:production@cell-a` | Unique jobs, job rate limits and other atomic keys of the application |
| Broadcast channels in Redis, such as `cell-a:orders` | Claims of `OnOneServer` and `PerTenant()` tasks |
| `queue:restart` and `schedule:interrupt` | HTTP rate limits and idempotency keys |
| Overlap locks of its scheduled tasks | Overlap locks of `OnOneServer` and `PerTenant()` tasks |
| Claims of its other scheduled tasks | Keys that your code writes through `IRedisConnection` |

A `PerTenant()` task therefore runs once for each tenant and due minute, in one of the installations.
Queue names in your code, in `queue:work --queue=` and in `queue:failed` stay without the name of the installation.
Set `APP_INSTANCE` before the first deploy, or let the queue run empty before you change it.
Jobs that are already stored keep the old name, and no worker of the new name takes them.

As soon as one installation has a name, give a name to every installation on the same database.
An installation without a name matches the failed jobs of all installations.
There `queue:failed` lists the jobs of the others as `cell-a:default`, and `queue:flush` and `queue:prune-failed` delete them.
`queue:retry` stores such a job for the worker of the wrong installation, and removes it from the failed jobs of its own.

### Replacing a release

With `APP_INSTANCE`, each scheduler claims each due task before it runs it.
So the schedulers of the old and the new release can run at the same time, and each task still runs once for each minute.
Start the new scheduler first, and then stop the old one.

On `SIGTERM`, a worker finishes its job and takes no other job, and a scheduler finishes its task and leaves the rest of the minute to the other scheduler.
A task that is still in its `Before` hook does not start, and the other scheduler can run it.
With a single scheduler, this tick of the task is lost.
Both then exit with code 0.
Give the container a stop period longer than the longest job, because the container runtime kills the process when the period ends.
A `Schedule.Call` task that passes its cancellation token on stops early, and does not run again for that minute.

`serve`, `queue:work`, `schedule:work` and the readiness checks do not compare migrations.
An old release therefore starts on a database that already has the migrations of a newer release.
Only the `migrate` commands refuse such a database, so do not run them each time a container starts.
The migrations of a release must work with the code of the release before it.

## Shared maintenance mode

Set `MAINTENANCE_DRIVER=cache` to store maintenance state in the configured cache store under a dedicated `maintenance:<APP_NAME>:<APP_ENV>` scope, which ends in `@<APP_INSTANCE>` when that is set.
Running `cache:clear` or `CacheStore.ClearAsync()` never deletes maintenance mode state.
Each process caches the observed maintenance state for 1 second, and only one refresh runs at a time.

When a process already has a known state, the request that starts a refresh waits at most 250 ms before serving the known state while the refresh finishes in the background.
Every other request arriving during that refresh serves the known state immediately when the known state is at most 5 seconds old; when the known state is older than 5 seconds, requests join the refresh until 250 ms after it started.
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

## Cluster-wide WebSocket presence

The built-in WebSocket server synchronizes presence channels across all WebSocket nodes over `IBroadcastBackplane` without creating Redis keys or requiring external presence storage.
Every WebSocket server keeps the full presence state in memory: its own local members plus one table per peer server, so memory usage on each WebSocket server scales with the total number of active presence members across all channels and nodes.

Each server generates a new node ID on process start, numbers its own batched presence changes (`1, 2, 3, ...`) and publishes them in order.
Every 5 seconds each WebSocket server publishes a heartbeat containing its node ID and latest sequence number.
A receiver that detects a sequence gap or an unknown server requests that server's full state; the response carries its sequence number, is split into bounded parts (up to 32 KB per part), and coalesces repeated requests for the same state within 1 second into one answer.
A server that is silent for 15 seconds is removed along with all of its members; if it later returns, peers treat it as unknown and request its full state.
A server that shuts down cleanly publishes a single goodbye message so peers remove its members immediately, and a newly started server requests everybody's state once its backplane subscription is ready.
Servers without WebSocket clients (such as broadcast-only web nodes or queue workers) do not subscribe to the backplane, do not send heartbeats, and do not appear as presence servers.

In steady state with no joins or leaves, each WebSocket server publishes 0.2 backplane messages per second (one 5-second heartbeat, or 0.6 messages per second across 3 servers).
During a measured 1,200-member join burst and clean stop across two hubs over local Redis, delta batching completes the full join burst and goodbye teardown in about 3 seconds (roughly 400 joins per second end-to-end, emitting ~10-20 batched delta messages and 1 goodbye message instead of 2,400 individual presence frames).

Set `BROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS` (default `1000`, `0` for unlimited) to cap distinct users in any single presence channel across the cluster.
A further distinct user is refused with `pusher:subscription_error` (`code: 4301`), while a second tab of a member who is already present on any server is always accepted.
Because each server checks the limit against its local merged view, the limit may be exceeded slightly when two servers accept new users at the same moment.

Do not run WebSocket servers with cluster-wide presence alongside older Larasharp versions without it in the same cluster; legacy `pusher_internal:*` messages arriving from the backplane are ignored.
